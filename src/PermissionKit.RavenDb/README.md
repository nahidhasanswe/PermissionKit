# PermissionKit.RavenDb

RavenDB stores for [PermissionKit](https://github.com/nahidhasanswe/PermissionKit): resources, role, user and default permissions, plus a unit of work that is **one RavenDB transaction**, so a manager write either commits completely or not at all.

```sh
dotnet add package PermissionKit.RavenDb --prerelease
```

```
PermissionKit.Abstractions  ←  PermissionKit  ←  PermissionKit.RavenDb  (+ RavenDB.Client)
```

The package brings `PermissionKit` (managers, evaluator, cache) and the RavenDB client with it. You still own the `IDocumentStore`.

## Quick start

```csharp
using Raven.Client.Documents;

IDocumentStore store = new DocumentStore { Urls = new[] { "http://localhost:8080" }, Database = "myapp" }.Initialize();
// the store is a host-owned singleton; PermissionKit never disposes it

builder.Services.AddPermissionKit<string>()            // the user key can be string, int, long or Guid
    .AddRavenDbStores(store, o => o.EnsureIndexesOnStartup = true)
    .AddAspNetCore();
```

`AddRavenDbStores` also accepts a factory, `Func<IServiceProvider, IDocumentStore>`. The store is deliberately not registered as `IDocumentStore` in the container, so the container cannot dispose it.

## How it works

**A manager write.** The managers call `IPermissionKitUnitOfWork.ExecuteAsync(work)`. `RavenPermissionKitUnitOfWork` opens **one session** for the whole work: every store call made inside it joins that session, reads see its pending changes, and nothing is sent to the server until the work finishes. Then one `SaveChanges` commits every document in a single ACID transaction. If the work throws, the session is discarded (that is the rollback). Nested calls join the outer unit of work. After the commit the manager invalidates the policy cache precisely.

**Outside a unit of work** (calling a store directly) every write opens its own session and saves once, so even a cascade is atomic.

**Concurrency.** Every session uses `OptimisticConcurrencyMode.Writes`: each document that is written or deleted must be unchanged since it was loaded, and a new document must not exist yet. On a `ConcurrencyException` the **whole unit of work runs again** in a fresh session (up to `MaxConcurrencyRetries` attempts, with a short random pause), so the work must be safe to repeat; after the last attempt an `InvalidOperationException` ("kept changing... try again") is thrown. Resources that were only *read* to validate a grant are guarded with a no-op patch carrying their change vector, so a grant racing a resource update or delete conflicts instead of leaving a grant of an undeclared permission. Grants on the same resource do not conflict with each other. Creating a resource that exists (any casing) throws `InvalidOperationException`, also when two creators race.

**Cascade.** Deleting a resource, or removing a permission from it, removes that permission from every grant in the same transaction. Candidates come from the static index `PkGrants/ByKeys` queried with `WaitForNonStaleResults()` (default 15 second timeout), so a grant saved a moment ago is found; grant documents already touched by the current session (not yet saved, invisible to the index) are visited as well. Emptied grant documents are deleted.

## Documents

| Collection | Id | Content |
|---|---|---|
| `PkResources` | `pkresources/{lower-cased name}` | `Name`, declared `Permissions` |
| `PkGrants` | `pkgrants/role/{key}`, `pkgrants/user/{key}`, `pkgrants/default` | `Key`, `Keys` (lower-cased permission strings) |

RavenDB ids are case-insensitive, so resource names (case-insensitive by contract) are lower-cased, and role and user keys (case-sensitive) are percent-encoded: every UTF-8 byte except `a-z 0-9 - _ .` becomes `%XX`, so `Admin` and `admin` are different documents. Ids are limited to 512 bytes. Empty sets delete the document. The static index `PkGrants/ByKeys` indexes `Keys`; user keys are stored as invariant text.

## Features

- Resources, role, user and default permission stores, plus a real transactional `IPermissionKitUnitOfWork` (rollback on failure).
- Case-insensitive resource names and permissions; case-sensitive role keys; `string`, `int`, `long` and `Guid` user keys.
- Optimistic concurrency with automatic re-run of the unit of work.
- No-op writes are skipped (an unchanged set is not rewritten).
- Direct writes to the registered stores flush the policy cache (see [Cache note](#cache-note)).
- Optional index deployment at startup.

## Configuration reference

`PermissionKitRavenOptions`, set through the `configure` argument of `AddRavenDbStores`:

| Option | Default | Meaning |
|---|---|---|
| `MaxPermissionsPerDocument` | `50000` | Most permissions one resource, role, user or the default set may hold. More throws `PermissionValidationException`. |
| `MaxConcurrencyRetries` | `10` | Attempts for a write when another writer changed the same document first (minimum 1). |
| `EnsureIndexesOnStartup` | `false` | Registers a hosted service that deploys the `PkGrants/ByKeys` index when the application starts. |

The database is the one the `IDocumentStore` points at; there is no option for collection names.

## Setup and initialization

RavenDB creates collections on first write, so the only thing to deploy is the index. Either set `EnsureIndexesOnStartup = true`, or run it from a deployment step:

```csharp
await PermissionKitRavenInitializer.EnsureIndexesAsync(store, ct);
```

It is safe to repeat. Without it the first cascade query makes RavenDB create an auto-index instead, which also works but is slower the first time.

## Customization

- **Limits:** `MaxPermissionsPerDocument` and `MaxConcurrencyRetries` above.
- **User key type:** the key type of `AddPermissionKit<TUserKey>()`; the stores are registered for it automatically.
- **Database and security:** configure the `DocumentStore` yourself (URLs, database, certificate, conventions). PermissionKit only uses `OpenAsyncSession()`.
- **Order of builder calls:** `AddRavenDbStores` returns the non-generic `IPermissionKitBuilder`, so call typed methods such as `AddDistributedCache()`, `AddUserRoleResolver<T>()` or `UseUserKeyParser(...)` **before** it:

  ```csharp
  builder.Services.AddPermissionKit<Guid>()
      .AddDistributedCache()                    // typed methods first
      .AddRavenDbStores(store)                  // then the store package (non-generic builder)
      .AddAspNetCore();
  ```

- **Mixing with other stores:** `AddRavenDbStores` replaces earlier registrations of all four stores **and** the unit of work, and later registrations win. To keep one aggregate elsewhere, replace that service on `builder.Services` after the call. The RavenDB transaction does not span the other database.
- **Wiring by hand:** `RavenSessionAccessor(IDocumentStore, PermissionKitRavenOptions?)` is public; create one per scope (request) and share it between the stores of that scope.

## Cache note

Writes through the managers invalidate the policy cache precisely (only the affected users). `AddRavenDbStores` also wraps the four registered stores, so a write made **directly** to a store (not through a manager) flushes the whole policy cache. Writes that bypass those stores entirely (another application, the RavenDB Studio) are not seen until the cache entry expires (`CacheDuration`). See [Caching in the PermissionKit README](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit/README.md#caching).

## Limits and behavior to know

- **Loads by id are never stale:** `FindByNameAsync`, grant reads, `FindPermissionsAsync` (a permission belongs to the resource named by its first part, so declarations are loaded by id) and the validation of a grant.
- **Listing** (`ListAsync`, `ListRolesAsync`) scans the document id prefix: no index, never stale. `ListAsync` does not see resources created earlier in the same uncommitted unit of work; `ListRolesAsync` merges the roles that unit touched. Ordering is by id, which equals name order for names made of `a-z 0-9 - _ .`. A `ListAsync` search scans every resource (substring match on the lower-cased name).
- **Cascade staleness:** the cascade waits for the index (`WaitForNonStaleResults`, default 15 s); on a very large database or a busy server it can time out.
- The session request limit is raised to 100 000 for PermissionKit sessions.
- **Sessions are used sequentially:** do not run store calls of one scope (request) in parallel.
- **Casing:** granted permissions come back lower-cased (resources keep their declared casing); comparison is case-insensitive everywhere. Role keys are case-sensitive.
- **Errors:** granting a permission no resource declares throws `InvalidOperationException` at store level (the managers throw `PermissionValidationException` first).
- The store belongs to the host: PermissionKit never disposes it.

## Verification status

The shared store contract (`StoreConformanceTests`, 16 tests) and the RavenDB-specific tests (16: concurrent writers, cascade, rollback of a failed unit of work, large role, case-insensitivity, builder wiring...), 32 in total, pass against **RavenDB 7.2, a single unsecured node, community license**. Cluster (multi-node) write semantics and secured servers are not tested. See the [test project README](https://github.com/nahidhasanswe/PermissionKit/blob/main/tests/PermissionKit.RavenDb.Tests/README.md) to run them yourself.

## Related packages

- [`PermissionKit`](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit/README.md): managers, evaluator, caching, builder.
- [`PermissionKit.Abstractions`](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit.Abstractions/README.md): the store contracts this package implements.
- [`PermissionKit.AspNetCore`](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit.AspNetCore/README.md): `[HasPermission]` and middleware.
- Other stores: `PermissionKit.EntityFrameworkCore`, `PermissionKit.MongoDb`, `PermissionKit.DynamoDb`, `PermissionKit.CosmosDb`.
