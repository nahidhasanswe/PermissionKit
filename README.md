<p align="center">
  <img src="assets/logo.svg" alt="PermissionKit logo" width="128" height="128">
</p>

<h1 align="center">PermissionKit</h1>

<p align="center">Identity-agnostic permissions for .NET</p>

<p align="center">

[![CI](https://github.com/nahidhasanswe/PermissionKit/actions/workflows/ci.yml/badge.svg)](https://github.com/nahidhasanswe/PermissionKit/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/vpre/PermissionKit.svg?label=nuget)](https://www.nuget.org/packages/PermissionKit)
[![Downloads](https://img.shields.io/nuget/dt/PermissionKit.svg)](https://www.nuget.org/packages/PermissionKit)
[![License](https://img.shields.io/github/license/nahidhasanswe/PermissionKit.svg)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Status](https://img.shields.io/badge/status-beta-orange)

</p>

Permission management for .NET that does not care how you do authentication or where your users live. Declare **resources** with permissions like `order:read.everyone`, grant them to **roles**, **users** or **everyone**, and protect endpoints with `[HasPermission]`.

> **Beta.** Packages are published as `0.x-beta.N` pre-releases while the API settles; expect breaking changes between betas. Install with `--prerelease`.

## Packages

| Package | What it is | NuGet |
|---|---|---|
| [`PermissionKit.Abstractions`](src/PermissionKit.Abstractions/README.md) | `Permission` model, store and service interfaces, options. No dependencies. | [![NuGet](https://img.shields.io/nuget/vpre/PermissionKit.Abstractions.svg)](https://www.nuget.org/packages/PermissionKit.Abstractions) [![Downloads](https://img.shields.io/nuget/dt/PermissionKit.Abstractions.svg)](https://www.nuget.org/packages/PermissionKit.Abstractions) |
| [`PermissionKit`](src/PermissionKit/README.md) | Managers, policy evaluation, caching (memory or distributed), wildcards, in-memory stores, DI builder. | [![NuGet](https://img.shields.io/nuget/vpre/PermissionKit.svg)](https://www.nuget.org/packages/PermissionKit) [![Downloads](https://img.shields.io/nuget/dt/PermissionKit.svg)](https://www.nuget.org/packages/PermissionKit) |
| [`PermissionKit.AspNetCore`](src/PermissionKit.AspNetCore/README.md) | `[HasPermission]`, authorization handler, middleware, claims transformation, claim helpers. | [![NuGet](https://img.shields.io/nuget/vpre/PermissionKit.AspNetCore.svg)](https://www.nuget.org/packages/PermissionKit.AspNetCore) [![Downloads](https://img.shields.io/nuget/dt/PermissionKit.AspNetCore.svg)](https://www.nuget.org/packages/PermissionKit.AspNetCore) |
| [`PermissionKit.EntityFrameworkCore`](src/PermissionKit.EntityFrameworkCore/README.md) | EF Core stores and model configuration (SQL Server, PostgreSQL, SQLite, other providers). | [![NuGet](https://img.shields.io/nuget/vpre/PermissionKit.EntityFrameworkCore.svg)](https://www.nuget.org/packages/PermissionKit.EntityFrameworkCore) [![Downloads](https://img.shields.io/nuget/dt/PermissionKit.EntityFrameworkCore.svg)](https://www.nuget.org/packages/PermissionKit.EntityFrameworkCore) |
| [`PermissionKit.MongoDb`](src/PermissionKit.MongoDb/README.md) | MongoDB stores (transactions on replica sets, optimistic concurrency). | [![NuGet](https://img.shields.io/nuget/vpre/PermissionKit.MongoDb.svg)](https://www.nuget.org/packages/PermissionKit.MongoDb) [![Downloads](https://img.shields.io/nuget/dt/PermissionKit.MongoDb.svg)](https://www.nuget.org/packages/PermissionKit.MongoDb) |
| [`PermissionKit.DynamoDb`](src/PermissionKit.DynamoDb/README.md) | Amazon DynamoDB stores. | [![NuGet](https://img.shields.io/nuget/vpre/PermissionKit.DynamoDb.svg)](https://www.nuget.org/packages/PermissionKit.DynamoDb) [![Downloads](https://img.shields.io/nuget/dt/PermissionKit.DynamoDb.svg)](https://www.nuget.org/packages/PermissionKit.DynamoDb) |
| [`PermissionKit.CosmosDb`](src/PermissionKit.CosmosDb/README.md) | Azure Cosmos DB (NoSQL) stores. | [![NuGet](https://img.shields.io/nuget/vpre/PermissionKit.CosmosDb.svg)](https://www.nuget.org/packages/PermissionKit.CosmosDb) [![Downloads](https://img.shields.io/nuget/dt/PermissionKit.CosmosDb.svg)](https://www.nuget.org/packages/PermissionKit.CosmosDb) |
| [`PermissionKit.RavenDb`](src/PermissionKit.RavenDb/README.md) | RavenDB stores (one transactional session per unit of work). | [![NuGet](https://img.shields.io/nuget/vpre/PermissionKit.RavenDb.svg)](https://www.nuget.org/packages/PermissionKit.RavenDb) [![Downloads](https://img.shields.io/nuget/dt/PermissionKit.RavenDb.svg)](https://www.nuget.org/packages/PermissionKit.RavenDb) |

Dependency direction: `Abstractions` ← `PermissionKit` ← {`AspNetCore`, `EntityFrameworkCore`, `MongoDb`, `DynamoDb`, `CosmosDb`, `RavenDb`}. Only the user key (any type) and role key (a string) are known to the library: no ASP.NET Identity, no IdentityServer. Targets .NET 10.

## Install

```sh
dotnet add package PermissionKit.AspNetCore --prerelease
dotnet add package PermissionKit.EntityFrameworkCore --prerelease   # or MongoDb, DynamoDb, CosmosDb, RavenDb
```

## Quick start

```csharp
// Program.cs
builder.Services.AddDbContext<PermissionKitDbContext<string>>(o => o.UseSqlite("Data Source=app.db"));
builder.Services.AddPermissionKit<string>()                    // the user key type: string, int, long, Guid...
    .AddEntityFrameworkStores<PermissionKitDbContext<string>>()
    .AddAspNetCore();

var app = builder.Build();
app.UseAuthentication();
app.UsePermissionKit();
app.UseAuthorization();

app.MapGet("/orders", [HasPermission("order:read.everyone", "order:all")] () => ...);   // any of these
```

Several `[HasPermission]` attributes on one endpoint mean *all of them*. Declare permissions once at startup and grant them where needed:

```csharp
await resources.SyncAsync(new[] { new PermissionResource("order", new[] { Permission.Parse("order:all"), Permission.Parse("order:delete") }) });
await roles.SetAsync("editor", new[] { Permission.Parse("order:delete") });
await users.SetAsync("user-42", new[] { Permission.Parse("order:all") });
await defaults.SetAsync(new[] { Permission.Parse("order:read.everyone") });   // IDefaultPermissionManager: everyone, incl. anonymous
```

A complete runnable app is in [`samples/MinimalApi`](samples/MinimalApi): `dotnet run --project samples/MinimalApi` (it refuses to start outside the Development environment), then try
`curl -H 'X-User: admin' -X PUT -H 'Content-Type: application/json' -d '["order:delete"]' localhost:5000/admin/roles/editor/permissions`
(the sample uses a header-based development login; use your real authentication in an app).

## Choosing a store

Pick one; each registers all five stores and the unit of work. Call typed builder methods such as `AddDistributedCache()` **before** the store call.

```csharp
.AddEntityFrameworkStores<PermissionKitDbContext<string>>()                   // PermissionKit.EntityFrameworkCore
.AddMongoStores(mongoClient.GetDatabase("app"))                               // PermissionKit.MongoDb
.AddDynamoDbStores(dynamoClient)                                              // PermissionKit.DynamoDb
.AddCosmosDbStores(cosmosClient.GetDatabase("app"))                           // PermissionKit.CosmosDb
.AddRavenDbStores(documentStore)                                              // PermissionKit.RavenDb
.AddInMemoryStores()                                                          // PermissionKit (tests, prototypes)
```

| Store | Transactions | Verified on | Notes |
|---|---|---|---|
| EF Core | yes | SQLite, SQL Server 2022, PostgreSQL 16 | no migrations shipped; generate them from your context |
| MongoDB | replica set / sharded only | MongoDB 7 (replica set and standalone) | create indexes with `PermissionKitMongoInitializer` |
| DynamoDB | no (conditional writes + retry) | DynamoDB Local | capped at 10 000 permissions per role/user |
| Cosmos DB | no (ETag + retry) | Linux emulator only, **not a real account** | cascade is a cross-partition query |
| RavenDB | yes (one session per unit of work) | RavenDB 7.2, single node | |
| In memory | n/a | unit tests | |

Other EF Core providers (MySQL, Oracle) should work through the EF package but are not verified. Any other database can be supported by implementing the five store interfaces in `PermissionKit.Abstractions` and passing `StoreConformanceTests`. Granted permissions come back lower-cased from the NoSQL stores (resources keep their declared casing); checks are case-insensitive everywhere.

## Configuration

```csharp
builder.Services.AddPermissionKit<string>(o =>
{
    o.PermissionClaimType = "permission";           // claim type added for each effective permission
    o.CacheDuration = TimeSpan.FromMinutes(10);     // TimeSpan.Zero disables caching
    o.ScopeWildcards.Enabled = true;                // order:all, order:read.all (off by default)
    o.TrustTokenPermissionClaims = false;           // ignore permission claims that arrive in tokens (default)
});
```

`UserIdClaimType` (default `sub`, then `NameIdentifier`) and `RoleClaimType` are configurable too. Register `IUserRoleResolver<TUserKey>` to load roles from your own store instead of role claims.

## Concepts

- **Permission**: `resource:action` or `resource:action.scope`, compared case-insensitively. A permission must belong to a declared resource before it can be granted; the managers enforce this.
- **Effective permissions** of a caller = default ∪ their user permissions ∪ the permissions of their roles. Anonymous callers get the default permissions only.
- **Roles** come from `IUserRoleResolver<TUserKey>` if you register one, otherwise from the principal's role claims.
- **Wildcards** (off by default): with `o.ScopeWildcards.Enabled = true`, `order:all` covers every permission of `order`, `order:all.everyone` covers every action with scope `everyone`, and `order:read.all` covers `order:read` with any scope (not the unscoped one). The wildcard names (`all`) are configurable, and either rule can be turned off by setting its name to null. Wildcards never cross resources. Granted wildcards are expanded into the policy (and the claims), and `[HasPermission]` also honours wildcard claims that arrive in a token when `TrustTokenPermissionClaims` is on.
- **Caching**: policies are cached per user for `CacheDuration` (10 minutes by default), in memory or via `IDistributedCache` (`.AddDistributedCache()`). Writes through the managers invalidate it: a role, default or resource change clears everything, a user change clears that user. A policy that was being loaded while a revocation happened is discarded, not cached. Writes made directly to a store bypass the managers and are not seen until the cache expires, so use the managers (`IDefaultPermissionManager` included).
- **Token claims**: permission claims that arrive inside a token are **ignored by default**; the middleware replaces them with what the stores say, so revoking a permission works immediately. Set `TrustTokenPermissionClaims = true` only if you issue those claims yourself and accept that revocation waits for the token to expire.
- **User key**: one container supports one user-key type. A caller counts as signed in only through an *authenticated* identity, and numeric keys must be written canonically (`16`, not `0x10`). Make sure keys are unique across all your identity providers.
- **Custom storage**: implement the interfaces in `PermissionKit.Abstractions` and register them with `.AddResourceStore<T>()` and friends. Subclass `StoreConformanceTests` (in `tests/PermissionKit.Tests`) to run the same contract tests used for the in-memory and EF stores.

## Documentation

- Each package has its own README (linked in the table above) with usage and caveats.
- [`plan.md`](plan.md): design, behaviour of every component, known limitations.
- [`samples/MinimalApi`](samples/MinimalApi): runnable example on SQLite, SQL Server or MongoDB.
- XML documentation ships with every package (IntelliSense).

## Build and test

```sh
dotnet build
dotnet test                                  # unit, ASP.NET Core and SQLite tests; needs no servers
dotnet pack -c Release -o artifacts
```

Tests against real databases (SQL Server, PostgreSQL, MongoDB, DynamoDB, Cosmos DB, RavenDB) live in `tests/PermissionKit.*.Tests` projects that are **not** in the solution because they need a running server; each folder's README has the Docker command and the environment variable to set.

## CI and releases

- [`ci.yml`](.github/workflows/ci.yml) builds, tests and packs on every push to `main` and every pull request.
- [`release.yml`](.github/workflows/release.yml) publishes all packages to NuGet when a version tag is pushed. **While in beta only `-beta` tags are accepted:**
  ```sh
  git tag v0.1.0-beta.2 && git push origin v0.1.0-beta.2
  ```
  Set the repository variable `ALLOW_STABLE_RELEASE=true` when the first stable version is intended.
- Publishing uses NuGet trusted publishing, so no API key is stored: nuget.org needs a trusted-publishing policy for this repository and `release.yml`, and the repository secret `NUGET_USER` must hold the nuget.org username (not the email) that owns the policy. Optionally create an environment named `nuget` with required reviewers so each release needs an approval.

## Contributing

Issues and pull requests are welcome. Run `dotnet test` before sending a change; a new store must pass `StoreConformanceTests`.

## License

Apache License 2.0, see [LICENSE](LICENSE).
