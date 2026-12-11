# PermissionKit.MongoDb

MongoDB stores for [PermissionKit](https://www.nuget.org/packages/PermissionKit), an identity-agnostic permission library for .NET: resources, role permissions, user permissions and default permissions, one document per aggregate, with optimistic concurrency and (where the server allows) real transactions.

```sh
dotnet add package PermissionKit.MongoDb --prerelease
```

```
PermissionKit.Abstractions  ←  PermissionKit  ←  PermissionKit.MongoDb  (+ MongoDB.Driver)
```

It replaces the in-memory stores and the unit of work of `PermissionKit` with MongoDB ones. Add [`PermissionKit.AspNetCore`](https://www.nuget.org/packages/PermissionKit.AspNetCore) for the web integration.

## Quick start

```csharp
var database = new MongoClient("mongodb://localhost:27017").GetDatabase("myapp");

builder.Services.AddPermissionKit<string>()          // user key: string, int, long, Guid or ObjectId
    .AddMongoStores(database, o => o.EnsureIndexesOnStartup = true)
    .AddAspNetCore();
```

`AddMongoStores` also has an overload that takes a factory, `Func<IServiceProvider, IMongoDatabase>`, for when the database comes from DI. Your `IMongoClient` stays yours: the container never disposes it.

## How it works

**Data model.** Each aggregate is one document, with its permissions embedded as an array. A write to a role, a user, the default set or a resource therefore touches exactly one document and is atomic by itself. Every document has a numeric `Version`.

**A manager write.** You call a manager (for example `IRolePermissionManager.SetAsync`). It runs inside `IPermissionKitUnitOfWork.ExecuteAsync`:

1. the manager validates the permissions (they must be declared on a resource), diffs them against the stored set and skips no-op writes,
2. the store reads the document, then replaces it with a conditional filter `_id = ... AND Version = <the version it read>` and `Version + 1`,
3. after the work commits, the manager invalidates the policy cache precisely.

**Concurrency control.** If the conditional replace matches nothing (another writer got there first), or two writers insert the same new document, the store re-reads and tries again, up to 5 attempts; then it throws `InvalidOperationException` ("kept changing"). Resource updates work the same way.

**Transactions only where the server has them.** On first use the unit of work asks the server (`hello`) whether it is a replica set or a sharded cluster (once, then remembered). If yes, the managers run validation, diff and write in one transaction (`WithTransactionAsync`, which also retries transient transaction errors), and a nested unit of work joins the running one. On a **standalone** server there are no transactions: the work simply runs. Each write is still atomic per document, and the cascades are ordered and idempotent (grants are removed before the resource changes), so a crash can leave a still-declared permission but never a grant of an undeclared one.

## Storage layout

| Collection | `_id` | Content |
|---|---|---|
| `pk_resources` | lower-cased resource name | `Name`, declared `Permissions` (declared casing), lower-cased `Keys`, `Version` |
| `pk_role_permissions` | role key (case-sensitive) | granted `Keys` (lower-cased permissions), `Version` |
| `pk_user_permissions` | user key | granted `Keys`, `Version` |
| `pk_default_permissions` | `"default"` | granted `Keys`, `Version` |

A role, user or default set with no permissions has no document (an empty set deletes it). `Guid` user keys are stored as standard UUIDs; the class map is registered for PermissionKit's own document type only, so nothing global changes for your application.

## Features

- Resource, role, user and default stores plus a transaction-aware unit of work, registered scoped.
- Optimistic concurrency per document, with automatic re-read and retry.
- Cascades: deleting a resource, or removing a permission from it, removes the affected grants from every role, user and the default set (roles and users left empty are deleted).
- User keys of type `string`, `int`, `long`, `Guid` (and `ObjectId`, which the driver stores natively; the tests cover string, int, long and Guid).
- Idempotent index creation, optionally on startup.
- Direct store writes flush the policy cache (see [Cache](#cache)).

## Configuration reference

`PermissionKitMongoOptions`, set through `AddMongoStores(database, o => ...)`:

| Option | Default | Meaning |
|---|---|---|
| `ResourcesCollection` | `"pk_resources"` | Collection of resources and their declared permissions. |
| `RolePermissionsCollection` | `"pk_role_permissions"` | One document per role. |
| `UserPermissionsCollection` | `"pk_user_permissions"` | One document per user. |
| `DefaultPermissionsCollection` | `"pk_default_permissions"` | The single document of default permissions. |
| `MaxPermissionsPerDocument` | `50000` | Most permissions one resource, role, user or the default set may hold. More is rejected with a `PermissionValidationException`. |
| `EnsureIndexesOnStartup` | `false` | Creates the indexes when the application starts (a hosted service). |

## Setup

MongoDB has no migrations. Create the indexes once, either on startup or from a deployment step. It is safe to repeat.

```csharp
// on startup
.AddMongoStores(database, o => o.EnsureIndexesOnStartup = true)

// or as a deployment step
var db = new MongoCollections(database, Options.Create(new PermissionKitMongoOptions()));
await PermissionKitMongoInitializer.EnsureIndexesAsync(db);
```

`PermissionKitMongoInitializer.EnsureIndexesAsync(MongoCollections)` creates an ascending index on `Keys` in the resources, roles and users collections (the `_id` index already makes names, roles, users and the default document unique); these serve permission lookups and grant removal during cascades. Pass the same collection names you configured. Collections themselves are created by MongoDB on first write.

## Customization

- **Names and limits:** the options above. Use `MaxPermissionsPerDocument` to cap how many permissions one document can hold (MongoDB limits a document to 16 MB; the default stays far below that).
- **Mix with other stores:** the builder's typed methods replace single stores, for example `.AddResourceStore<MyStore>()` after `.AddMongoStores(...)`. Each replaced store is wrapped for cache invalidation again.
- **Order of calls:** `AddMongoStores` returns the non-generic `IPermissionKitBuilder`, so call typed builder methods first:

```csharp
builder.Services.AddPermissionKit<Guid>()
    .AddDistributedCache()                 // typed method: before the store package
    .AddMongoStores(database)
    .AddAspNetCore();
```

- **User key type:** the key type you pass to `AddPermissionKit<TUserKey>` selects the user store (`MongoUserPermissionStore<TUserKey>`). One key type per container.

## Cache

Writes made through the managers invalidate exactly the affected cache entries. Writes made directly to the registered stores (not through a manager) flush the **whole** policy cache, because `AddMongoStores` wraps the stores. Writes that never go through them (the mongo shell, another application) are not seen until the cache expires. See [Caching](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit/README.md#caching).

## Limits and behavior to know

- **Granted permissions come back lower-cased** (resources keep their declared casing). Comparison is case-insensitive everywhere, so checks are unaffected; to show a permission in its declared casing, read it through the resource.
- **Document size.** A document is capped at `MaxPermissionsPerDocument` permissions (default 50 000), far below MongoDB's 16 MB.
- **Conflicts.** After 5 lost races on one document the write throws `InvalidOperationException`; retry the call.
- **No rollback on a standalone server.** A failure part-way through a multi-step manager write is not undone; re-running finishes it.
- **Unknown permissions.** Granting a permission no resource declares fails (`PermissionValidationException` from the managers, `InvalidOperationException` if you call a store directly).
- **Lifetime.** Stores and the unit of work are scoped; the collections helper and the transaction detection are singletons.

## Verification status

Verified on **MongoDB 7**, on both a **replica set** (transactions available) and a **standalone** server: 43 tests, covering the shared store contract, concurrent writers, cascades, transaction rollback, Guid/int/long user keys and the sample app (`tests/PermissionKit.MongoDb.Tests`). Not covered: retryable-write edge cases under failover, sharded clusters, Atlas.

## Related packages

- [`PermissionKit`](https://www.nuget.org/packages/PermissionKit): managers, evaluator, caching.
- [`PermissionKit.Abstractions`](https://www.nuget.org/packages/PermissionKit.Abstractions): the store contracts.
- [`PermissionKit.AspNetCore`](https://www.nuget.org/packages/PermissionKit.AspNetCore): `[HasPermission]` and the request pipeline.
- Other stores: [`PermissionKit.EntityFrameworkCore`](https://www.nuget.org/packages/PermissionKit.EntityFrameworkCore), [`PermissionKit.DynamoDb`](https://www.nuget.org/packages/PermissionKit.DynamoDb), [`PermissionKit.CosmosDb`](https://www.nuget.org/packages/PermissionKit.CosmosDb), [`PermissionKit.RavenDb`](https://www.nuget.org/packages/PermissionKit.RavenDb).
- Source and issues: [github.com/nahidhasanswe/PermissionKit](https://github.com/nahidhasanswe/PermissionKit).
