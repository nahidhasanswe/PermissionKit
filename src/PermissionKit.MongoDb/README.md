# PermissionKit.MongoDb

MongoDB stores for [PermissionKit](https://github.com/nahidhasanswe/PermissionKit): resources, role, user and default permissions.

```csharp
var database = new MongoClient("mongodb://localhost:27017").GetDatabase("myapp");

builder.Services.AddPermissionKit<string>()          // the user key can be string, int, long, Guid or ObjectId
    .AddMongoStores(database, o => o.EnsureIndexesOnStartup = true)
    .AddAspNetCore();
```

## How data is stored
One document per aggregate, permissions embedded (single-document writes are atomic):

| Collection | `_id` | Content |
|---|---|---|
| `pk_resources` | lower-cased resource name | `Name`, declared `Permissions`, lower-cased `Keys`, `Version` |
| `pk_role_permissions` | role key (case-sensitive) | granted `Keys`, `Version` |
| `pk_user_permissions` | user key | granted `Keys`, `Version` |
| `pk_default_permissions` | `"default"` | granted `Keys`, `Version` |

Names and sizes are configurable through `PermissionKitMongoOptions`. A role or user may hold up to `MaxPermissionsPerDocument` (50 000) permissions.

## Things to know
- **No migrations.** Create the indexes once with `PermissionKitMongoInitializer.EnsureIndexesAsync(...)` or set `EnsureIndexesOnStartup`. It is safe to repeat.
- **Transactions need a replica set or sharded cluster.** There the managers run validation, diff and write in one transaction. On a standalone server each write is still atomic and cascades are ordered and idempotent (grants are removed before the resource), so a crash can leave a still-declared permission but never a grant of an undeclared one.
- **Concurrent writers** are handled by a per-document `Version` check with automatic re-read and retry.
- **Granted permissions come back lower-cased** (resources keep their declared casing). Comparison is case-insensitive everywhere, so checks are unaffected; if you show granted permissions to users, read them through the resource.
- **Guid user keys** are stored as standard UUIDs; the mapping only affects PermissionKit's own documents.
- The container never disposes your `IMongoClient`.
