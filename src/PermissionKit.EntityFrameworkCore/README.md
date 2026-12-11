# PermissionKit.EntityFrameworkCore

The Entity Framework Core stores for [PermissionKit](https://www.nuget.org/packages/PermissionKit), an identity-agnostic permission library for .NET. It keeps resources, role grants, user grants and default grants in five relational tables, either inside your own `DbContext` or in a separate one, and makes every manager write one database transaction. It works with any EF Core relational provider; SQLite, SQL Server and PostgreSQL are verified (see [Collation and case](#collation-and-case)).

```sh
dotnet add package PermissionKit.EntityFrameworkCore --prerelease
```

```
PermissionKit.Abstractions  ←  PermissionKit  ←  PermissionKit.EntityFrameworkCore  (+ Microsoft.EntityFrameworkCore.Relational 10)
```

You add your own EF provider package (`Microsoft.EntityFrameworkCore.SqlServer`, `Npgsql.EntityFrameworkCore.PostgreSQL`, ...) as usual; this package only needs the relational base.

## Quick start

**A. In your existing `DbContext`** (one database, one migration history):

```csharp
public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyPermissionKitConfiguration<string>(new PermissionKitEfOptions { Schema = "auth" });
    }
}

services.AddDbContext<AppDbContext>(o => o.UseSqlServer(connectionString));
services.AddPermissionKit<string>().AddEntityFrameworkStores<AppDbContext>();
```

**B. A separate `PermissionKitDbContext<TUserKey>`** (its own database or its own migrations):

```csharp
services.AddDbContext<PermissionKitDbContext<string>>(o => o.UseSqlServer(permissionConnectionString));
services.AddPermissionKit<string>().AddEntityFrameworkStores<PermissionKitDbContext<string>>();
```

Then create the tables with a migration (see [Migrations](#migrations)) and declare your resources through `IResourceManager`. No `using` is needed beyond your own: `AddEntityFrameworkStores` lives in `Microsoft.Extensions.DependencyInjection` and `ApplyPermissionKitConfiguration` in `Microsoft.EntityFrameworkCore`; `PermissionKitEfOptions` and `PermissionKitDbContext<T>` are in `PermissionKit.EntityFrameworkCore`.

`AddEntityFrameworkStores<TContext>` registers (scoped, replacing any earlier registration) `IResourceStore`, `IRolePermissionStore`, `IUserPermissionStore<TUserKey>`, `IDefaultPermissionStore` and `IPermissionKitUnitOfWork`, and wraps the stores so direct writes flush the policy cache (see [Cache note](#cache-note)). It returns the non-generic `IPermissionKitBuilder`.

## How it works

- **Tables.** Five tables, no foreign keys to your user or role tables (role and user keys are plain values you control).
- **Normalized key columns.** Resource names and permissions are stored twice: the original casing for display, and a lower-cased `NormalizedName` / `NormalizedKey` with a unique index. All lookups use the normalized column, so matching behaves the same on every database collation.
- **Grants point at permissions.** A role, user or default grant stores a `PermissionId` (a foreign key to the declared permission), not a string. A permission must exist before it can be granted; granting an unknown one throws (the managers validate this first and raise `PermissionValidationException`).
- **Unit of work = one transaction.** `EfPermissionKitUnitOfWork<TContext>` runs a manager write inside a single transaction, created through the provider's execution strategy so retrying strategies (such as SQL Server's) can replay it as a unit. If the caller already opened a transaction on the context, the work joins it.
- **Cascade through foreign keys.** Deleting a resource deletes its permissions, which deletes every role, user and default grant of them; the database does it, in the same transaction.
- **Change-tracker hygiene.** Stores are scoped to your context. After a failed `SaveChanges` the unsaved PermissionKit entries are detached (otherwise every later save on that scoped context would retry them and fail the same way), and after a rollback all tracked PermissionKit entities are dropped because their original values (for example the concurrency stamp) no longer match the database. Stores also re-read current rows before each write instead of trusting what the scope loaded earlier. Only PermissionKit's own entities are touched, never yours.

## Table and column layout

Default table names are shown; every name is configurable ([Customization](#customization)).

| Table (entity) | Columns | Constraints |
|---|---|---|
| `PkResources` (`PkResource`) | `Id` (Guid, app-generated), `Name` (128), `NormalizedName` (128), `ConcurrencyStamp` (Guid, concurrency token) | PK `Id`; unique `NormalizedName` |
| `PkResourcePermissions` (`PkResourcePermission`) | `Id`, `ResourceId`, `Action` (64), `Scope` (64; empty string = no scope), `NormalizedKey` (258; lower-cased `resource:action.scope`) | PK `Id`; FK `ResourceId` to `PkResources`, cascade; unique `NormalizedKey` |
| `PkRolePermissions` (`PkRolePermission`) | `Id`, `RoleKey` (default 450), `PermissionId` | PK `Id`; FK `PermissionId` to `PkResourcePermissions`, cascade; unique `(RoleKey, PermissionId)` |
| `PkUserPermissions` (`PkUserPermission<TUserKey>`) | `Id`, `UserId` (`TUserKey`; default 450 when `string`), `PermissionId` | PK `Id`; FK `PermissionId`, cascade; unique `(UserId, PermissionId)` |
| `PkDefaultPermissions` (`PkDefaultPermission`) | `Id`, `PermissionId` | PK `Id`; FK `PermissionId`, cascade; unique `PermissionId` |

The entity classes are public if you want to query the tables yourself (read-only is safest; write through the managers).

## Features

### Transactions

Every manager write (`SetAsync`, `CreateAsync`, `UpdateAsync`, `DeleteAsync`, `SyncAsync`...) runs through `IPermissionKitUnitOfWork`, so validation, diffing and writes are atomic: if anything fails, nothing is kept. To make your own work and PermissionKit's writes atomic together, open a transaction on the same context and call the managers inside it; the unit of work joins it.

```csharp
await using var tx = await db.Database.BeginTransactionAsync();
await roles.SetAsync("editor", new[] { Permission.Parse("order:read") });   // joins tx, not retried on conflict
db.Orders.Add(order);
await db.SaveChangesAsync();
await tx.CommitAsync();
```

### Retry on write conflicts

Two writers can race, for example both creating the same resource or both setting the same role. The loser fails with a `DbUpdateException` (unique-index or concurrency conflict). The unit of work then rolls back, waits a short random pause, and runs the whole unit again: the work re-reads and re-diffs, so the second try sees the other writer's rows.

- Default: **5 attempts** in total, with a growing random pause between them.
- Tune it with `AddEntityFrameworkStores<TContext>(o => o.MaxAttempts = n)`; **`1` disables retrying**.
- When every attempt fails, the **last `DbUpdateException` is rethrown**.
- A **caller-owned transaction is not retried** (the work just joins it): it is yours to retry, and a failed statement may have aborted it.

```csharp
services.AddPermissionKit<string>()
    .AddEntityFrameworkStores<AppDbContext>(o => o.MaxAttempts = 8);
```

### Cascade on delete

`DeleteAsync` on a resource, and `UpdateAsync` that drops a permission from a resource, remove every grant of the affected permissions (role, user and default) through the foreign-key cascade. Nothing is left pointing at a permission that no longer exists.

### Key length limits

String keys have column limits. A value that would not fit is rejected up front with a `PermissionValidationException` (before the transaction starts), instead of being truncated or failing inside the database. SQLite ignores column lengths, but SQL Server and PostgreSQL would fail the write, so the check uses the model's configured length on every provider.

| Value | Limit | Configurable |
|---|---|---|
| Resource name | 128 | no |
| Action | 64 | no |
| Scope | 64 | no |
| Role key | 450 | `RoleKeyMaxLength` |
| User key (only when `TUserKey` is `string`) | 450 | `UserKeyMaxLength` |

### Collation and case

Resource names and permissions are case-insensitive everywhere because they use the lower-cased normalized columns. **Role keys and string user keys are compared with your database's collation**, so their case behavior differs per provider:

| Provider | Status | Role / user key comparison |
|---|---|---|
| SQLite | verified | case-sensitive (binary) |
| SQL Server 2022 | verified | case-insensitive with the default collation |
| PostgreSQL 16 | verified | case-sensitive by default |
| MySQL, Oracle, others | not verified | follows the column collation; test it before relying on it |

If you need a specific behavior (for example case-insensitive role keys on PostgreSQL), normalize role keys in your app, or set a collation on the column in your own model configuration after `ApplyPermissionKitConfiguration`.

SQL Server and PostgreSQL are covered by test suites that run the shared store contract against a real server: lookups far beyond the 2100-parameter limit (lists are chunked), case-insensitive uniqueness, key length limits, stale-update rejection, concurrent writers and, on SQL Server, the retrying execution strategy. They are outside the solution because they need a server; see the [SQL Server](https://github.com/nahidhasanswe/PermissionKit/blob/main/tests/PermissionKit.EntityFrameworkCore.SqlServer.Tests/README.md) and [PostgreSQL](https://github.com/nahidhasanswe/PermissionKit/blob/main/tests/PermissionKit.EntityFrameworkCore.PostgreSql.Tests/README.md) test READMEs. The main suite (`PermissionKit.EntityFrameworkCore.Tests`) runs on in-memory SQLite.

### User key types

`TUserKey` can be `string`, `int`, `long` or `Guid` (any type EF Core can map and compare with `==`). Pick the same type you use in `AddPermissionKit<TUserKey>()`; `ApplyPermissionKitConfiguration<TUserKey>` and the context must agree. `UserKeyMaxLength` only applies to `string`.

## Configuration reference

`PermissionKitEfOptions` (shapes the model; used by `ApplyPermissionKitConfiguration` and `PermissionKitDbContext<TUserKey>`, the stores do not read it):

| Option | Default | Meaning |
|---|---|---|
| `Schema` | `null` (provider default) | Database schema for all five tables. |
| `TableNames.Resources` | `PkResources` | Table of resources. |
| `TableNames.ResourcePermissions` | `PkResourcePermissions` | Table of declared permissions. |
| `TableNames.RolePermissions` | `PkRolePermissions` | Role grants. |
| `TableNames.UserPermissions` | `PkUserPermissions` | User grants. |
| `TableNames.DefaultPermissions` | `PkDefaultPermissions` | Grants for everyone. |
| `RoleKeyMaxLength` | `450` | Max length of a role key. |
| `UserKeyMaxLength` | `450` | Max length of a user key; applied only when `TUserKey` is `string`. |

`PermissionKitEfWriteOptions` (configure with `AddEntityFrameworkStores<TContext>(o => ...)`):

| Option | Default | Meaning |
|---|---|---|
| `MaxAttempts` | `5` | Total tries for one write that fails with a `DbUpdateException`. `1` disables retrying; values below 1 behave as 1. |

## Migrations

The package ships **no migrations**: the tables belong to your model, so you own their history.

- **Existing context (A):** run `dotnet ef migrations add AddPermissionKit --context AppDbContext` in your project as usual, then `dotnet ef database update`. Change `Schema`, `TableNames` or key lengths *before* creating the migration; changing them later is a normal schema change to migrate.
- **Separate context (B):** run the same commands against `PermissionKitDbContext<TUserKey>`. EF needs a design-time way to build it: either your startup project registers it with `AddDbContext` (as in the quick start), or you add an `IDesignTimeDbContextFactory<PermissionKitDbContext<string>>`.

```sh
dotnet ef migrations add AddPermissionKit --context PermissionKitDbContext<string> --project YourProject
```

(Quote the context name for your shell; the namespace-qualified name `PermissionKit.EntityFrameworkCore.PermissionKitDbContext<string>` also works, or use the `PermissionKitDbContext\`1` form EF prints when it lists contexts.) Tests and throwaway databases can use `Database.EnsureCreatedAsync()` instead.

## Customization

- **Table names and schema:** set them on `PermissionKitEfOptions` (`Schema`, `TableNames.*`).
- **Your own context:** call `ApplyPermissionKitConfiguration<TUserKey>(options)` from `OnModelCreating` (option A). Any `DbContext` subclass works as `TContext`; it just has to include the model.
- **Options for the separate context:** `PermissionKitDbContext<TUserKey>` takes an optional `PermissionKitEfOptions` constructor argument, so register one to customize it:

  ```csharp
  services.AddSingleton(new PermissionKitEfOptions { Schema = "auth", RoleKeyMaxLength = 128 });
  services.AddDbContext<PermissionKitDbContext<string>>(o => o.UseNpgsql(connectionString));
  ```

- **One `PermissionKitEfOptions` per closed context type.** EF builds and caches the model once per context type, so the first options used for that type win. Do not expect two options objects to give one `AppDbContext` two layouts.
- **Order of calls.** `AddEntityFrameworkStores` returns the non-generic `IPermissionKitBuilder`, so call typed builder methods such as `AddDistributedCache()` or `AddUserKeyAccessor<T>()` *before* it:

  ```csharp
  services.AddPermissionKit<string>()
      .AddDistributedCache()
      .AddEntityFrameworkStores<AppDbContext>();
  ```

- **Mixing with custom stores.** `AddEntityFrameworkStores` replaces all five registrations, so a typed `AddDefaultPermissionStore<T>()` made *before* it is overridden, and the non-generic builder it returns has no typed methods. To keep one custom store, replace it afterwards with plain DI, for example `services.Replace(ServiceDescriptor.Scoped<IDefaultPermissionStore, MyDefaultStore>())`. Your store then is not wrapped for cache invalidation, and the EF unit of work only makes EF writes atomic. See [custom stores](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit.Abstractions/README.md#writing-a-custom-store).

## Cache note

Managers invalidate the policy cache precisely (only the affected user, role or resource). Writes made **directly to the registered stores** (not through a manager) cannot know who is affected, so the wrapped stores flush the **whole** policy cache. Writes outside PermissionKit entirely (raw SQL, another application, a migration script) cannot be seen; cached policies pick them up when they expire (`CacheDuration`). Prefer the managers. See the [core caching section](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit/README.md#caching).

## Behavior to know

- **Scoped.** Stores and the unit of work are scoped and use the context you pass as `TContext`; do not share one context across threads.
- **Retries replay your work.** When a write is retried, the whole manager operation runs again from the start, so do not put non-repeatable side effects inside the unit of work.
- **Resource updates are optimistic.** `PkResource.ConcurrencyStamp` is regenerated on every real update (not on a no-op), so a stale concurrent update is rejected rather than overwriting the other writer. It is a provider-neutral `Guid`, not `rowversion`.
- **Duplicates.** Creating a resource whose name already exists (any casing) is reported by the managers as a `PermissionValidationException`.
- **Unknown permissions.** Granting a permission that is not declared on a resource throws; the managers check this first.
- **Large lists.** Lookups of many keys are split into chunks of 500, so SQL Server's 2100-parameter limit is not hit.
- **Provider-specific.** Anything not listed as verified above (MySQL, Oracle, ...) is untested; the model uses only generic relational features (Guid keys, unique indexes, cascade).

## Related packages

| Package | Role |
|---|---|
| [`PermissionKit`](https://www.nuget.org/packages/PermissionKit) | Managers, evaluator, caching and the DI builder this package plugs into. |
| [`PermissionKit.Abstractions`](https://www.nuget.org/packages/PermissionKit.Abstractions) | The store and unit-of-work contracts implemented here. |
| [`PermissionKit.AspNetCore`](https://www.nuget.org/packages/PermissionKit.AspNetCore) | `[HasPermission]`, middleware and ASP.NET Core integration. |
| `PermissionKit.MongoDb`, `.DynamoDb`, `.CosmosDb`, `.RavenDb` | Alternative store packages; use one store package per application. |

Source and issues: [github.com/nahidhasanswe/PermissionKit](https://github.com/nahidhasanswe/PermissionKit).
