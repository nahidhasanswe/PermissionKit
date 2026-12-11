# PermissionKit.DynamoDb

Amazon DynamoDB stores for [PermissionKit](https://github.com/nahidhasanswe/PermissionKit): resources, role, user and default permissions.

```csharp
IAmazonDynamoDB client = new AmazonDynamoDBClient();   // yours: the container never disposes it

builder.Services.AddPermissionKit<string>()            // the user key can be string, int, long, Guid (stored as its invariant string)
    .AddDynamoDbStores(client, o => o.EnsureTablesOnStartup = true)
    .AddAspNetCore();
```

## How data is stored
Four on-demand (pay-per-request) tables, each with one string hash key `Id`. One item per aggregate, permissions embedded, so every write is a single atomic item write. There are no secondary indexes (they are only eventually consistent).

| Table | `Id` | Content |
|---|---|---|
| `pk_resources` | lower-cased resource name | `Name`, declared `Perms` (list), `Ver` |
| `pk_role_permissions` | role key (case-sensitive) | granted `Grants` (string set of lower-cased permissions), `Ver` |
| `pk_user_permissions` | user key | `Grants`, `Ver` |
| `pk_default_permissions` | `"default"` | `Grants`, `Ver` |

Table names (and a `TablePrefix`) are configurable through `PermissionKitDynamoDbOptions`.

## Design decisions and limits
- **400 KB item limit.** A resource, role, user or the default set lives in one item, so it is capped at `MaxPermissionsPerItem` (default 10 000, about 8 000 permissions of 40 characters fit). More is rejected with a `PermissionValidationException`; an item DynamoDB itself reports as too large is turned into the same exception. Chunking was deliberately not done: it would give up single-item atomicity, and 10 000 permissions on one role is far beyond normal use.
- **No index for "which permissions exist".** A permission `resource:action` is always declared by the resource named by its first segment (the managers enforce this, and the resource store rejects anything else), so `FindPermissionsAsync` and the check on every grant are one `BatchGetItem` of the few resource items involved.
- **Cascade = scan.** Deleting a resource, or removing a permission from it, first removes the affected grants, then changes the resource (idempotent, so a crash can leave a still-declared permission but never a grant of an undeclared one). Finding the grants is a filtered, consistent scan of the role, user and default tables (50 keys per filter), then one optimistic read-modify-write per hit; an item left empty is deleted. That cost is proportional to the size of those tables, which is acceptable because resource changes are rare admin or deployment operations. Role/user reads and writes never scan (`ListRolesAsync` and `ListAsync` do).
- **Optimistic concurrency.** Every item has a numeric `Ver`; writes are conditional (`attribute_not_exists` for new items, `Ver = :v` otherwise) with re-read and up to 10 retries with a short random pause. If it still loses, an `InvalidOperationException` ("kept changing") is thrown.
- **Empty set deletes the item.** All reads are strongly consistent.
- **Unit of work.** DynamoDB has no transaction spanning reads, so `IPermissionKitUnitOfWork` runs the work directly. Stores retry their own conflicts; if a `ConditionalCheckFailedException` still escapes the work, the whole work is run again (3 attempts). Nothing is rolled back on failure; every store operation is atomic per item and idempotent, so re-running finishes an interrupted one. Keep work passed to it safe to repeat.
- **Granted permissions come back lower-cased** (resources keep their declared casing); comparison is case-insensitive everywhere.

## Things to know
- **No migrations.** Call `PermissionKitDynamoDbInitializer.EnsureTablesAsync(new DynamoTables(client, Options.Create(options)))` once (deployment step) or set `EnsureTablesOnStartup`. It creates missing tables, waits until they are active, and is safe to repeat. The runtime needs `dynamodb:CreateTable`/`DescribeTable` only for that step; at run time it uses `GetItem`, `BatchGetItem`, `PutItem`, `DeleteItem` and `Scan`.
- `DynamoTables` holds the client and resolved names; it is registered as a singleton (not the client itself).
