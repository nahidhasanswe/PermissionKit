# PermissionKit

Permission management for .NET that does not care how you do authentication or where your users live. Declare **resources** with permissions like `order:read.everyone`, grant them to **roles**, **users** or **everyone**, and protect endpoints with `[HasPermission]`.

| Package | Purpose |
|---|---|
| `PermissionKit.Abstractions` | `Permission` model, store and service interfaces, options |
| `PermissionKit` | managers, policy evaluation, caching, in-memory stores, DI builder |
| `PermissionKit.EntityFrameworkCore` | EF Core stores and model configuration |
| `PermissionKit.AspNetCore` | `[HasPermission]`, middleware, claim helpers |

Targets .NET 10. Only the user key (any type) and role key (a string) are known to the library: no ASP.NET Identity, no IdentityServer.

## Quick start

```csharp
// Program.cs
builder.Services.AddDbContext<PermissionKitDbContext<string>>(o => o.UseSqlite("Data Source=app.db"));
builder.Services.AddPermissionKit<string>()
    .AddEntityFrameworkStores<PermissionKitDbContext<string>>()
    .AddAspNetCore();

var app = builder.Build();
app.UseAuthentication();
app.UsePermissionKit();
app.UseAuthorization();

app.MapGet("/orders", [HasPermission("order:read.everyone", "order:all")] () => ...);
```

Declare permissions once at startup and grant them where needed:

```csharp
await resources.SyncAsync(new[] { new PermissionResource("order", new[] { Permission.Parse("order:all"), Permission.Parse("order:delete") }) });
await roles.SetAsync("editor", new[] { Permission.Parse("order:delete") });   // roles.SetAsync(roleId or name, ...)
await users.SetAsync("user-42", new[] { Permission.Parse("order:all") });
await defaults.SetAsync(new[] { Permission.Parse("order:read.everyone") });   // IDefaultPermissionManager: everyone, incl. anonymous
```

A complete runnable app is in [`samples/MinimalApi`](samples/MinimalApi): `dotnet run --project samples/MinimalApi` (it refuses to start outside the Development environment), then try
`curl -H 'X-User: admin' -X PUT -H 'Content-Type: application/json' -d '["order:delete"]' localhost:5000/admin/roles/editor/permissions`
(the sample uses a header-based development login; use your real authentication in an app).

## Concepts

- **Permission**: `resource:action` or `resource:action.scope`, compared case-insensitively. A permission must belong to a declared resource before it can be granted; the managers enforce this.
- **Effective permissions** of a caller = default ∪ their user permissions ∪ the permissions of their roles. Anonymous callers get the default permissions only.
- **Roles** come from `IUserRoleResolver<TUserKey>` if you register one, otherwise from the principal's role claims.
- **Wildcards** (off by default): with `o.ScopeWildcards.Enabled = true`, `order:all` covers every permission of `order`, `order:all.everyone` covers every action with scope `everyone`, and `order:read.all` covers `order:read` with any scope (not the unscoped one). The wildcard names (`all`) are configurable, and either rule can be turned off by setting its name to null. Wildcards never cross resources. Granted wildcards are expanded into the policy (and the claims), and `[HasPermission]` also honours wildcard claims that arrive in a token when `TrustTokenPermissionClaims` is on.
- **Caching**: policies are cached per user for `CacheDuration` (10 minutes by default), in memory or via `IDistributedCache` (`.AddDistributedCache()`). Writes through the managers invalidate it: a role, default or resource change clears everything, a user change clears that user. A policy that was being loaded while a revocation happened is discarded, not cached. Writes made directly to a store bypass the managers and are not seen until the cache expires, so use the managers (`IDefaultPermissionManager` included).
- **Token claims**: permission claims that arrive inside a token are **ignored by default**; the middleware replaces them with what the stores say, so revoking a permission works immediately. Set `TrustTokenPermissionClaims = true` only if you issue those claims yourself and accept that revocation waits for the token to expire.
- **User key**: one container supports one user-key type. A caller counts as signed in only through an *authenticated* identity, and numeric keys must be written canonically (`16`, not `0x10`). Make sure keys are unique across all your identity providers.
- **Custom storage**: implement the interfaces in `PermissionKit.Abstractions` and register them with `.AddResourceStore<T>()` and friends. Subclass `StoreConformanceTests` (in `tests/PermissionKit.Tests`) to run the same contract tests used for the in-memory and EF stores.

## Build and test

```
dotnet build
dotnet test
dotnet pack -c Release -o artifacts
```

## Notes

- Licensed under the Apache License 2.0 (see `LICENSE`); the packages declare `Apache-2.0`. The repository URL is set in `Directory.Build.props`.
- The EF package ships no migrations. Generate them from your own context.

## Databases

| Store | Package | Verified on |
|---|---|---|
| EF Core | `PermissionKit.EntityFrameworkCore` | SQLite, SQL Server 2022, PostgreSQL 16 |
| MongoDB | `PermissionKit.MongoDb` | MongoDB 7 (replica set and standalone) |
| DynamoDB | `PermissionKit.DynamoDb` | DynamoDB Local |
| Cosmos DB (NoSQL) | `PermissionKit.CosmosDb` | Linux vNext emulator only, not a real account |
| RavenDB | `PermissionKit.RavenDb` | RavenDB 7.2 single node |
| In memory | `PermissionKit` | tests and prototypes |

Other EF Core providers (MySQL, Oracle) should work through the EF package but are not verified. Any other database can be supported by implementing the five store interfaces and passing `StoreConformanceTests`.

## Testing against real servers

`tests/PermissionKit.EntityFrameworkCore.SqlServer.Tests`, `...PostgreSql.Tests`, `...MongoDb.Tests`, `...DynamoDb.Tests`, `...CosmosDb.Tests` and `...RavenDb.Tests` run the store contract on real servers (see their READMEs; connection strings come from environment variables). The sample uses it with `Database__Provider=SqlServer` (or `MongoDb`) and `ConnectionStrings__PermissionKit=<connection string>`.
