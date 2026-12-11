# PermissionKit.RavenDb

RavenDB storage for [PermissionKit](https://github.com/nahidhasanswe/PermissionKit): resources, role, user and default permissions, plus a unit of work that is one RavenDB transaction.

```csharp
IDocumentStore store = /* host-owned singleton, initialized with your database */;

services.AddPermissionKit<string>()
        .AddRavenDbStores(store, o => o.EnsureIndexesOnStartup = true);
```

The document store belongs to the host: PermissionKit never disposes it. Call `PermissionKitRavenInitializer.EnsureIndexesAsync(store)` from a deployment step instead of `EnsureIndexesOnStartup` if you prefer. Typed builder methods such as `AddDistributedCache()` must come before `AddRavenDbStores`, which returns the non-generic builder. Last registration wins (`services.Replace`).

## Documents
| Collection | Id | Content |
|---|---|---|
| `PkResources` | `pkresources/{lower-cased name}` | `Name`, declared `Permissions` |
| `PkGrants` | `pkgrants/role/{key}`, `pkgrants/user/{key}`, `pkgrants/default` | `Key`, `Keys` (lower-cased permission strings) |

RavenDB ids are case-insensitive, so resource names (case-insensitive by contract) are lower-cased, and role and user keys (case-sensitive) are percent-encoded: everything except `a-z 0-9 - _ .` becomes `%XX`, so `Admin` and `admin` are different documents. Ids are limited to 512 bytes. Empty sets delete the document. Static index `PkGrants/ByKeys` indexes `Keys`.

## Transactions and concurrency
- One scoped `RavenSessionAccessor` per request. Inside `IPermissionKitUnitOfWork.ExecuteAsync` all store calls share **one session**; nothing is sent until the work finishes, then one `SaveChanges` commits every document atomically. An exception in the work discards the session (rollback). Reads in the work see the pending changes (loads by id are served from the session).
- Outside a unit of work every write opens its own session and saves once (a cascade is therefore also atomic).
- Optimistic concurrency (`OptimisticConcurrencyMode.Writes`) on every document that is written. On a conflict the **whole unit of work runs again** in a fresh session (up to `MaxConcurrencyRetries`, default 10, with jitter), so the work must be safe to repeat. Resources that were only read to validate a grant are guarded with a no-op patch carrying their change vector, so a grant racing a resource delete or update conflicts instead of leaving a dangling grant.
- Creating a resource that exists (any casing) throws `InvalidOperationException`, also when two creators race.

## Queries, staleness
- Loads by id are never stale: `FindByNameAsync`, grant reads, `FindPermissionsAsync` (a permission belongs to the resource named by its first part, so declarations are loaded by id), the grant validation.
- `ListAsync` and `ListRolesAsync` scan the document id prefix (no index, never stale). `ListAsync` does not see resources created earlier in the same uncommitted unit of work; `ListRolesAsync` merges the roles that unit touched. Ordering is by id, which equals name order for names made of `a-z 0-9 - _ .`.
- The cascade (removing a permission from a resource, deleting a resource) uses `PkGrants/ByKeys` with `WaitForNonStaleResults()` (default 15 s timeout) so grants saved a moment before are found, and also visits the grant documents touched by the current unit of work (invisible to the index until saved).

## Limits
- `MaxPermissionsPerDocument` (default 50 000) rejects bigger sets with `PermissionValidationException`.
- The session request limit is raised to 100 000 for PermissionKit sessions.
- Sessions are used sequentially: do not run store calls of one scope in parallel.
- Verified against RavenDB 7.2 (community license), a single node, unsecured. Cluster (multi-node) write semantics are not tested.
