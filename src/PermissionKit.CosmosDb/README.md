# PermissionKit.CosmosDb

Azure Cosmos DB for NoSQL stores for [PermissionKit](https://github.com/nahidhasanswe/PermissionKit): resources, role, user and default permissions, plus a unit of work that retries on write conflicts. It uses `Microsoft.Azure.Cosmos` directly (not the EF Core Cosmos provider).

```sh
dotnet add package PermissionKit.CosmosDb --prerelease
```

```
PermissionKit.Abstractions  ←  PermissionKit  ←  PermissionKit.CosmosDb  (+ Microsoft.Azure.Cosmos)
```

The package brings `PermissionKit` (managers, evaluator, cache) and the Cosmos SDK with it. You still own the `CosmosClient`.

## Quick start

```csharp
using Microsoft.Azure.Cosmos;

var client = new CosmosClient(connectionString);       // you own the client; PermissionKit never disposes it
var database = client.GetDatabase("myapp");

builder.Services.AddPermissionKit<string>()            // the user key can be string, int, long or Guid
    .AddCosmosDbStores(database, o => o.EnsureContainersOnStartup = true)
    .AddAspNetCore();
```

`AddCosmosDbStores` also accepts a factory, `Func<IServiceProvider, Database>`, when the database comes from DI. It does **not** register the `CosmosClient` for you.

## How it works

**Data model.** One container (partition key `/pk`) holds one item per aggregate with the permissions embedded in it. Evaluating a user is a handful of point reads (the default set, the user, one per role) and no queries.

**A manager write.** The managers (`IRolePermissionManager`, `IResourceManager`...) call `IPermissionKitUnitOfWork.ExecuteAsync(work)`. The work validates the input, reads the current set, diffs it and writes only what changed, then the manager invalidates the policy cache precisely. On Cosmos the unit of work runs the work **directly, not atomically**: transactional batch only works inside one logical partition and PermissionKit spans several. If a `CosmosException` with status 412 (precondition failed) or 409 (conflict) escapes the work, the whole work is run again, up to 3 attempts. Every manager write is idempotent, so a repeat is safe, and a failure half way leaves each item either old or new.

**Concurrency.** Each write is guarded by the item ETag (`IfMatchEtag`). A grant write that loses the race (412, or 409 on create) re-reads and retries in place, up to 8 attempts, then throws `InvalidOperationException` ("kept changing... try again"). The same 8-attempt loop guards resource updates and deletes.

**Cascade.** Deleting a resource, or removing a permission from it, must remove that permission from every grant. Grants live in other partitions, so this is **one cross-partition query plus one write per affected grant** (emptied items are deleted). Order: grants first, then the resource. Both steps are idempotent, so after a crash a repeat finishes the job. A permission can stay declared without being granted, but a grant of an undeclared permission never survives. Treat resource deletion as an administrative operation.

## Storage layout

One container (default `permissionkit`), one item per aggregate:

| Item | Partition key (`pk`) | `id` | Content |
|---|---|---|---|
| resource | `res` (all resources together) | escaped lower-cased name | `name`, `nameKey`, declared `permissions`, lower-cased `keys` |
| role | `r\|<roleKey>` (case-sensitive) | `grant` | `key`, granted `keys` |
| user | `u\|<userKey>` | `grant` | granted `keys` |
| default | `default` | `grant` | granted `keys` |

Every item also carries `type` (`resource`, `role`, `user`, `default`). Resource ids are `Uri.EscapeDataString` of the lower-cased name, because Cosmos ids may not contain `/ \ ? #`. User keys are stored as invariant text (a `Guid` as lower-case `D`). Items are serialized by PermissionKit itself with System.Text.Json through the SDK's stream APIs, so the serializer settings of your `CosmosClient` do not matter.

## Features

- Resources, role, user and default permission stores, plus `IPermissionKitUnitOfWork`.
- Case-insensitive resource names and permissions; case-sensitive role keys; `string`, `int`, `long` and `Guid` user keys.
- ETag optimistic concurrency with automatic retry; no lost updates between concurrent writers.
- No-op writes are skipped (an unchanged set is not rewritten).
- Direct writes to the registered stores flush the policy cache (see [Cache note](#cache-note)).
- Optional container creation at startup, with optional provisioned throughput.

## Configuration reference

`PermissionKitCosmosOptions`, set through the `configure` argument of `AddCosmosDbStores`:

| Option | Default | Meaning |
|---|---|---|
| `ContainerName` | `"permissionkit"` | The single container that holds every item type (partition key path `/pk`). Ignored if you build `PermissionKitCosmosContext` yourself from your own `Container`. |
| `MaxPermissionsPerDocument` | `10000` | Most permissions one resource, role, user or the default set may hold. More throws `PermissionValidationException`. |
| `ContainerThroughput` | `null` | Provisioned RU/s used when `EnsureContainersAsync` creates the container. `null` uses the account default (or serverless). Has no effect on an existing container. |
| `EnsureContainersOnStartup` | `false` | Registers a hosted service that creates the database and container when the application starts. |

## Setup and initialization

There are no migrations. Either set `EnsureContainersOnStartup = true`, or call the initializer once from a deployment step:

```csharp
await PermissionKitCosmosInitializer.EnsureContainersAsync(database, options: null, ct);
```

It creates the database if missing and the container with partition key `/pk` (using `ContainerName` and `ContainerThroughput` from the options you pass), and is safe to repeat. Pass the same `PermissionKitCosmosOptions` you gave the builder if you changed the container name.

## Customization

- **Names and limits:** `ContainerName`, `MaxPermissionsPerDocument` and `ContainerThroughput` above. Keep `MaxPermissionsPerDocument` well under about 20 000: an item is limited to 2 MB (10 000 permissions is roughly 0.6 MB for a resource).
- **User key type:** the key type of `AddPermissionKit<TUserKey>()`; the stores are registered for it automatically.
- **Partitioning:** fixed by design (`res`, `r|role`, `u|user`, `default`). The container must use `/pk`.
- **Order of builder calls:** `AddCosmosDbStores` returns the non-generic `IPermissionKitBuilder`, so call typed methods such as `AddDistributedCache()`, `AddUserRoleResolver<T>()` or `UseUserKeyParser(...)` **before** it:

  ```csharp
  builder.Services.AddPermissionKit<Guid>()
      .AddDistributedCache()                    // typed methods first
      .AddCosmosDbStores(database)              // then the store package (non-generic builder)
      .AddAspNetCore();
  ```

- **Mixing with other stores:** `AddCosmosDbStores` replaces earlier registrations of all four stores **and** the unit of work, and later registrations win. To keep one aggregate elsewhere, replace that service on `builder.Services` after the call. The Cosmos unit of work does not span the other database.
- **Several containers or your own `Container`:** construct `PermissionKitCosmosContext(Container, PermissionKitCosmosOptions)` yourself and register the store classes (`CosmosResourceStore`, `CosmosRolePermissionStore`, `CosmosUserPermissionStore<TUserKey>`, `CosmosDefaultPermissionStore`, `CosmosPermissionKitUnitOfWork`) by hand.

## Cache note

Writes through the managers invalidate the policy cache precisely (only the affected users). `AddCosmosDbStores` also wraps the four registered stores, so a write made **directly** to a store (not through a manager) flushes the whole policy cache. Writes that bypass those stores entirely (another application, the Data Explorer) are not seen until the cache entry expires (`CacheDuration`). See [Caching in the PermissionKit README](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit/README.md#caching).

## Limits and behavior to know

- **Request path is cheap.** Evaluating a user is point reads (1 RU each for items under 1 KB; larger items cost more) with no queries. Resource listing and permission lookups are single-partition queries on `res`.
- **Hot partition.** All resources share the `res` partition (20 GB and one physical partition's throughput). Resources are few and small and are read only when validating writes; the grants spread over many partitions.
- **Cross-partition work:** the cascade (see above) and `ListRolesAsync` fan out over every partition. Do not call `ListRolesAsync` per request.
- **No transactions across items.** A resource update that removes permissions touches grants first and the resource second; a crash in between is finished by repeating the call.
- **2 MB item limit.** Enforced through `MaxPermissionsPerDocument`.
- **Casing.** Granted permissions come back lower-cased (resources keep their declared casing); comparison is case-insensitive everywhere. Role keys are case-sensitive.
- **Errors.** Granting a permission no resource declares throws `InvalidOperationException` at store level (the managers throw `PermissionValidationException` first); creating an existing resource (any casing) throws `InvalidOperationException`.
- The container never disposes your `CosmosClient`, and `AddCosmosDbStores` does not register it.
- `Newtonsoft.Json` is a package dependency only because the Cosmos SDK build targets require it; PermissionKit itself uses System.Text.Json.

## Verification status

The shared store contract (`StoreConformanceTests`, 16 tests) and the Cosmos-specific tests (7), 23 in total, pass against the Linux vNext preview emulator (`vnext-preview`, gateway mode over http, amd64 image under emulation). **Nothing has been run against a real Azure Cosmos DB account**, so RU costs, throttling (429) behavior and the cross-partition behavior at scale are unmeasured. See the [test project README](https://github.com/nahidhasanswe/PermissionKit/blob/main/tests/PermissionKit.CosmosDb.Tests/README.md) to run them yourself.

## Related packages

- [`PermissionKit`](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit/README.md): managers, evaluator, caching, builder.
- [`PermissionKit.Abstractions`](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit.Abstractions/README.md): the store contracts this package implements.
- [`PermissionKit.AspNetCore`](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit.AspNetCore/README.md): `[HasPermission]` and middleware.
- Other stores: `PermissionKit.EntityFrameworkCore`, `PermissionKit.MongoDb`, `PermissionKit.DynamoDb`, `PermissionKit.RavenDb`.
