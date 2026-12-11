# PermissionKit.CosmosDb

Azure Cosmos DB for NoSQL stores for [PermissionKit](https://github.com/nahidhasanswe/PermissionKit): resources, role, user and default permissions. Uses `Microsoft.Azure.Cosmos` directly (not the EF Core Cosmos provider).

```csharp
var client = new CosmosClient(connectionString);       // you own the client; the container never disposes it
var database = client.GetDatabase("myapp");

builder.Services.AddPermissionKit<string>()            // the user key can be string, int, long or Guid
    .AddCosmosDbStores(database, o => o.EnsureContainersOnStartup = true)
    .AddAspNetCore();
```

Without `EnsureContainersOnStartup`, call `PermissionKitCosmosInitializer.EnsureContainersAsync(database)` once (there are no migrations; it creates the database if needed and the container with partition key `/pk`, and is safe to repeat).

## How data is stored
One container (default `permissionkit`, partition key `/pk`), one item per aggregate, permissions embedded:

| Item | Partition key (`pk`) | `id` | Content |
|---|---|---|---|
| resource | `res` (all resources together) | escaped lower-cased name | `name`, `nameKey`, declared `permissions`, lower-cased `keys` |
| role | `r|<roleKey>` (case-sensitive) | `grant` | `key`, granted `keys` |
| user | `u|<userKey>` | `grant` | granted `keys` |
| default | `default` | `grant` | granted `keys` |

Items are serialized by PermissionKit with System.Text.Json through the SDK's stream APIs, so your `CosmosClient` serializer settings do not matter.

## Design and limits
- **Request path is cheap.** Evaluating a user is point reads (default, user, one per role: 1 RU each) with no queries. Resource listing and permission lookups are single-partition queries on `res`.
- **Hot partition.** All resources share the `res` partition (20 GB and one physical partition's throughput). Resources are few and small, and they are read only when validating writes, so this is fine; the grants spread over many partitions.
- **Cascade is cross-partition.** Deleting a resource or removing one of its permissions removes every grant of it. Grants live in other partitions, so this is one cross-partition query plus one write per affected grant (RU cost grows with partitions and grants). It is an administrative operation. Order: grants first, then the resource; both steps are idempotent, so after a crash a repeat finishes it. A permission can stay declared without being granted, but a grant of an undeclared permission never survives.
- **No transactions.** Transactional batch only works inside one logical partition and PermissionKit spans several, so it is not used. `IPermissionKitUnitOfWork` runs the work directly and re-runs it (up to 3 attempts) on 412 or 409. A failure half way leaves each item either old or new.
- **Optimistic concurrency** uses the item ETag (`IfMatchEtag`); a 412 re-reads and retries (up to 8 attempts), then throws `InvalidOperationException`.
- **2 MB item limit.** A resource, role, user or the default set may hold at most `MaxPermissionsPerDocument` (10 000) permissions; more throws `PermissionValidationException`.
- **Role listing** (`ListRolesAsync`) is a cross-partition query; do not call it per request.
- Granted permissions come back lower-cased (resources keep their declared casing); comparison is case-insensitive everywhere. User keys are stored as invariant text (Guid as lower-case `D`).
- `AddCosmosDbStores` replaces earlier store registrations and does not register the `CosmosClient`.

## Verification


**Status:** the shared store contract (`StoreConformanceTests`) and the Cosmos specific tests (23 in total) pass against the Linux vNext preview emulator (`vnext-preview`, gateway mode over http). Nothing has been run against a real Azure Cosmos DB account, so RU costs and the cross-partition behaviour at scale are unmeasured.
