# PermissionKit: extracting claims/permission management into standalone libraries

**Status: steps 1–5 implemented and hardened after a multi-agent code review** (the AmarShohor integration, step 6, is still to do). This file records the design as built. Where the build departed from the first draft, the reason is given.

## Context
The permission system in `Service/AmarShohor.Domain/Identity/` (Resource → Permission `resource:action.scope`, role permissions, user permissions, policy evaluation, claim injection) depended directly on:
- ASP.NET Identity (`UserManager<ApplicationUser>`, `RoleManager<ApplicationRole>`)
- AmarShohor storage entities, `IResourceRepository`, `IUnitOfWorkManager`
- AmarShohor Core helpers (`ServiceBase`, `ICacheManager`, `IObjectMapper`, `Check`, `IPagedList`)

It also had two duplicated `Permission`/`Policy` models and the same "diff permissions → add/remove" logic copy-pasted in four places.

Goal, achieved: a standalone set of libraries that knows only a **user key (generic `TUserKey`)** and a **role key (string: role id or name)**. No dependency on Identity, IdentityServer or AmarShohor. Storage is pluggable; EF Core ships as one implementation.

**Decisions:** Identity-agnostic. **Single target `net10.0`** (changed from `net6.0;net8.0`: only the .NET 10 SDK and runtime are installed, and tests must run). Root name and namespace `PermissionKit`.

## Packages
| Package | Purpose | Depends on |
|---|---|---|
| `PermissionKit.Abstractions` | Models, store and service interfaces, options | DI abstractions only |
| `PermissionKit` | Managers, evaluation, caches, in-memory stores, DI builder | Abstractions, Caching/Options/Hosting/Logging abstractions, Caching.Memory |
| `PermissionKit.EntityFrameworkCore` | Entities, model configuration, EF stores | Core, `Microsoft.EntityFrameworkCore.Relational` 10 |
| `PermissionKit.AspNetCore` | Middleware, `[HasPermission]`, authorization handler, claim helpers | Core, `Microsoft.AspNetCore.App` framework |

Why this name: it doesn't look like an official Microsoft package. Only `.AspNetCore` mentions ASP.NET. "Permission" describes the domain and avoids "Policy", which clashes with ASP.NET authorization policies. The `PermissionKit` ID was free on NuGet on 2026-12-11.

Conventions:
- Namespaces match package names (`PermissionKit.Abstractions`, `PermissionKit`, `PermissionKit.EntityFrameworkCore`, `PermissionKit.AspNetCore`). DI and `ModelBuilder`/`IApplicationBuilder` extensions live in `Microsoft.Extensions.DependencyInjection`, `Microsoft.EntityFrameworkCore` and `Microsoft.AspNetCore.Builder`, so no extra `using`.
- Entry points: `services.AddPermissionKit<TUserKey>()`, `.AddEntityFrameworkStores<TContext>()`, `.AddAspNetCore()`, `app.UsePermissionKit()`, `modelBuilder.ApplyPermissionKitConfiguration<TUserKey>()`, `[HasPermission(...)]`.
- EF entities and default tables use the `Pk` prefix.

## Repository layout (as built)
```
PermissionKit/                      (this directory is the library root)
├── PermissionKit.sln, global.json, Directory.Build.props, .gitignore
├── src/
│   ├── PermissionKit.Abstractions/
│   ├── PermissionKit/                      (Core)
│   ├── PermissionKit.EntityFrameworkCore/
│   └── PermissionKit.AspNetCore/
├── tests/
│   ├── PermissionKit.Tests/                (core, in-memory stores, shared store contract tests)
│   ├── PermissionKit.EntityFrameworkCore.Tests/   (SQLite in-memory)
│   └── PermissionKit.AspNetCore.Tests/     (in-process TestServer)
└── samples/MinimalApi/                     (EF + SQLite + [HasPermission], dev header login)
```
`Directory.Build.props` applies per folder: `src/` → `net10.0`, packable, docs, README packed, MIT metadata, `TreatWarningsAsErrors`; `tests/` → `net10.0`, not packable (NU1903 is a warning, caused by the SQLite test package); `samples/` → implicit usings, not packable. Package versions live in each `.csproj`; there is no central package management.

Dependency direction (one-way): `Abstractions ← Core ← AspNetCore`, `Abstractions ← Core ← EntityFrameworkCore`.

---

## 1. `PermissionKit.Abstractions`
**Models**
- `Permission`: `Resource`, `Action`, `Scope?`. Immutable, case-insensitive `IEquatable`, `ToString()` → `resource:action.scope` (scope omitted when null), `Parse`/`TryParse`. Resource: no `:` or whitespace. Action: no `:`, `.` or whitespace. Scope, if present: non-empty, no `:` or whitespace. Same string format as the existing claim values.
- `PermissionResource` (`Name`, `Permissions`), `RolePermissions` (`RoleKey`, `Permissions`), `UserPermissions<TUserKey>`.
- `PolicyResult<TUserKey>`: `UserId?`, `IsAnonymous` (needed because `UserId` is `default`, not null, for value-type keys), `Roles`, `Permissions`, `HasPermission(Permission)`, `HasAnyPermission(params string[])` (ignores unparseable strings).
- No paged-result type: `ListAsync` returns `IReadOnlyList<PermissionResource>` taking `search, offset, limit` (no total count; add a `CountAsync` if a UI needs one).

**Store interfaces (the custom-store extension point; every method takes a `CancellationToken`)**
- `IResourceStore`: `FindByNameAsync`, `ListAsync(search, offset, limit)`, `CreateAsync`, `UpdateAsync` (replaces the permission list), `DeleteAsync`, `FindPermissionsAsync` (returns the subset that exists).
- `IRolePermissionStore`: `GetPermissionsAsync(roleKey)`, batch `GetPermissionsAsync(IEnumerable<string>)` → `IReadOnlyCollection<RolePermissions>` (unknown roles omitted), `SetPermissionsAsync` (replace), `RemoveRoleAsync`, `ListRolesAsync`.
- `IUserPermissionStore<TUserKey>`: `GetPermissionsAsync`, `SetPermissionsAsync` (replace), `RemoveAsync`.
- `IDefaultPermissionStore`: `GetPermissionsAsync`, `SetPermissionsAsync` (permissions for everyone including anonymous; replaces the `"[anonymous]"` fake-user hack).
- `IUserRoleResolver<TUserKey>`: host-supplied `GetRolesAsync(userId)`. **Optional** (see Core).
- `IPermissionKitUnitOfWork`: `ExecuteAsync(Func<CancellationToken, Task> work)`, so stores can make multi-step writes atomic. Stores that can't may run the work directly.

**Service interfaces**
- `IResourceManager`, `IRolePermissionManager`, `IUserPermissionManager<TUserKey>`, `IDefaultPermissionManager`, `IPolicyEvaluator<TUserKey>` (`EvaluateAsync(userId)`, `EvaluateAsync(ClaimsPrincipal)`), `IPermissionChecker<TUserKey>`, `IUserKeyAccessor<TUserKey>` (`TryGetUserKey`).
- `IPolicyCache<TUserKey>`: `GetVersionAsync(userId)`, `GetAsync(userId, version)`, `SetAsync(userId, policy, version)`, `InvalidateUserAsync`, `InvalidateAllAsync`. The evaluator captures the version **before** loading; a write carrying an outdated version is dropped (memory cache) or lands under a key nobody reads (distributed cache), so a policy built from since-revoked data is never served.
- **`IPrincipalPermissionEvaluator`** (added during the build): a non-generic `EvaluateAsync(ClaimsPrincipal)` → permissions. It lets the ASP.NET Core package work without knowing `TUserKey`.

**Options**: `PermissionKitOptions`: `PermissionClaimType` (default `"permission"`), `UserIdClaimType` (default `"sub"`), `UserIdFallbackClaimType` (default `NameIdentifier`), `RoleClaimType` (default `ClaimTypes.Role`), `CacheDuration` (default 10 min; zero disables caching), `TrustTokenPermissionClaims` (default **false**: permission claims arriving in a token are ignored and replaced by the stores' answer, so revocation is immediate). `ScopeWildcards` (`ScopeWildcardOptions`): optional wildcard permissions, **off by default** (see "Scope wildcards" below).

**Exceptions**: `PermissionValidationException` (carries `InvalidPermissions`).

### Scope wildcards (`PermissionKitOptions.ScopeWildcards`)
`Enabled` (default `false`), `ActionWildcard` (default `"all"`), `ScopeWildcard` (default `"all"`). Setting a wildcard name to null or empty turns that rule off. When enabled, `PermissionWildcards.Covers(granted, required, options)` applies these rules (resource names must match; wildcards never cross resources):
- `order:all` (action wildcard, no scope) covers every permission of `order`, any action and any scope.
- `order:all.everyone` covers every action with scope `everyone` only.
- `order:read.all` (scope wildcard) covers `order:read` with any scope, but not the unscoped `order:read`.
- `order:all.all` covers every action with any scope, but not unscoped permissions.
- Anything without a wildcard is an exact, case-insensitive match, so enabling the feature changes nothing for existing grants.

Where it applies: `DefaultPolicyEvaluator` expands the merged default/user/role permissions using the declared permissions from `IResourceStore` (so the policy and the claims list every covered permission), also for anonymous callers. `PermissionAuthorizationHandler` additionally matches the principal's claims with `Covers`, so a wildcard claim that arrives in a token authorizes too, even without a store grant. `ClaimsPrincipal.HasPermission/HasAnyPermission` take an optional `ScopeWildcardOptions`. Trade-offs: claim sets get larger, and a permission added to a resource later reaches cached wildcard holders only after `CacheDuration` (the cache is not invalidated by resource changes).

## 2. `PermissionKit` (Core)
- `PermissionDiff.Compute(current, desired)` → `PermissionChanges(ToAdd, ToRemove)`. **Public**, one shared helper replacing the four copy-pasted diff loops; used by managers and by the EF stores.
- `ResourceManager<TUserKey>`: validates names and that permissions belong to the resource and aren't duplicated, existence checks and writes inside one unit of work, `SyncAsync` (create, update changed, delete stale, rejects duplicate names). Any change **invalidates all cached policies** (wildcards are expanded from declared permissions).
- `RolePermissionManager<TUserKey>` / `UserPermissionManager<TUserKey>` / `DefaultPermissionManager<TUserKey>`: reject blank role keys and null lists/entries, de-duplicate, and run validation (`IResourceStore.FindPermissionsAsync`), diff and write together in the unit of work, skipping the write when nothing changes. They then invalidate the cache with `CancellationToken.None` (role or default change → all; user change → that user), because the data has committed even if the request is cancelled.
- `DefaultPolicyEvaluator<TUserKey>`: default ∪ user ∪ roles, de-duplicated, then expanded when wildcards are enabled, roles loaded in one batch call, sequential awaits (EF contexts aren't thread-safe). Roles come from `IUserRoleResolver` if registered, otherwise from the principal's role claims. Anonymous principals (no user key) get default permissions only. A cached policy is ignored when role claims are the role source and the caller's role claims differ from the cached ones. `EvaluateAsync(userId)` without a role resolver does not touch the cache at all (its roles would be unknown). Role claims and the user key are read only from **authenticated identities**.
- `PermissionChecker<TUserKey>`, `PrincipalPermissionEvaluator<TUserKey>`.
- `ClaimsUserKeyAccessor<TUserKey>` (moved here from the ASP.NET package since it only needs `ClaimsPrincipal`): reads `sub`, falls back to `NameIdentifier`, only from authenticated identities; converts string/int/long/Guid with a `TypeConverter` and accepts only the canonical text (`16`, not `0x10` or ` 16`), or uses a custom `UserKeyParser<TUserKey>`.
- `MemoryPolicyCache<TUserKey>` (singleton; a version counter plus a cancellable change token; entries have `Size = 1`, so a host `SizeLimit` works) and `DistributedPolicyCache<TUserKey>` (JSON; the key contains a global generation plus a per-user token, so invalidation just changes the keys. A missing generation or per-user token, for example evicted by the server, is replaced by a new one: it fails closed. A corrupt entry is a miss).
- **Store wrappers** (`AddStoreCacheInvalidation`, called by `AddResourceStore` and friends and by every store package): the registered resource, role, user and default stores are wrapped, the original moves to a keyed registration. A write made directly on a store flushes the whole cache after it returns. Managers run their unit of work inside `InvalidationScope.Suppress()` so the wrapper stays quiet and they invalidate precisely (after commit, one user or all).
- `InMemory*` stores for all four store interfaces (thread-safe, reference implementation), `InMemoryUserRoleResolver` (test helper), `NoOpUnitOfWork`.
- **Builder**
  ```csharp
  services.AddPermissionKit<string>(o => { ... })      // PermissionKitBuilder<TUserKey> : IPermissionKitBuilder
          .AddDistributedCache()                       // optional, default is memory
          .AddResourceStore<T>() / .AddRolePermissionStore<T>() / .AddUserPermissionStore<T>()
          .AddDefaultPermissionStore<T>() / .AddUserRoleResolver<T>() / .AddUnitOfWork<T>() / .AddUserKeyAccessor<T>()
          .UseUserKeyParser(parser) / .AddInMemoryStores()
          .AddEntityFrameworkStores<TContext>()        // from the EF package; returns IPermissionKitBuilder
          .AddAspNetCore();                            // from the ASP.NET package
  ```
  Store methods **replace** earlier registrations (last call wins, so a custom store or EF can override a default). Defaults for cache, accessor, unit of work, managers and evaluators use `TryAdd`. `IPermissionKitBuilder` (non-generic: `Services`, `UserKeyType`) lets store packages offer `AddXxx<TContext>()` without making callers repeat the user-key type. `PermissionKitStartupValidator<TUserKey>` is a hosted service that fails startup, listing the missing registrations, if the resource, role, user or default store is absent, or if `AddDistributedCache()` was used without an `IDistributedCache`. `AddPermissionKit` refuses a second, different user-key type in the same container. `IUserRoleResolver` is not required.

Authorization checks inside managers (`policy:manage` etc.) are **not** in the library. They belong to the host.

## 3. `PermissionKit.EntityFrameworkCore`
- Entities (no FK to user or role tables): `PkResource` (`Name`, `NormalizedName`, `ConcurrencyStamp`), `PkResourcePermission` (`Action`, `Scope` where `""` means none, `NormalizedKey`), `PkRolePermission` (`RoleKey` string + `PermissionId`), `PkUserPermission<TUserKey>`, `PkDefaultPermission`. Guid ids. Deleting a resource or removing a permission cascades to every grant of it (database FK cascade).
- Lower-cased unique `NormalizedName` and `NormalizedKey` columns make lookups behave the same on every database collation. Concurrency uses a provider-neutral `Guid ConcurrencyStamp` on `PkResource` instead of `rowversion`, which SQLite doesn't generate. The grant tables are never updated, only inserted and deleted.
- `modelBuilder.ApplyPermissionKitConfiguration<TUserKey>(PermissionKitEfOptions?)` for an existing `DbContext`; `PermissionKitDbContext<TUserKey>` for a separate database. `PermissionKitEfOptions`: `Schema`, `TableNames` (`PkResources`, `PkResourcePermissions`, `PkRolePermissions`, `PkUserPermissions`, `PkDefaultPermissions`), `RoleKeyMaxLength`, `UserKeyMaxLength` (string keys only). EF caches one model per context type, so one options value per closed context type.
- Stores: `EfResourceStore<TContext>`, `EfRolePermissionStore<TContext>`, `EfUserPermissionStore<TContext, TUserKey>`, `EfDefaultPermissionStore<TContext>`, `EfPermissionKitUnitOfWork<TContext>` (one transaction through the execution strategy; joins an open transaction). Grant updates diff via `PermissionDiff` instead of delete-all/re-insert; `IN` lists are chunked at 500. `UpdateAsync` follows casing changes and does not touch the row or its concurrency stamp when nothing changed. Values longer than the model's column limits raise `PermissionValidationException` before any write (SQLite would not notice). **Tracker hygiene** (`PkTracking`): a failed `SaveChanges` detaches PermissionKit's pending entities, and the unit of work detaches all of them after a rollback and before a retry, so one failure no longer breaks later writes on the same scoped context. Only PermissionKit entities are touched.
- `AddEntityFrameworkStores<TContext>()` on `IPermissionKitBuilder` registers all stores plus the unit of work.
- No migrations are shipped; hosts generate them (see "Migrations" below). Role and user keys are compared with the database collation.

## 4. `PermissionKit.AspNetCore`
- `UsePermissionKit()` → `PermissionKitMiddleware`: evaluates the caller once per request, **removes the permission claims the caller arrived with** (unless `TrustTokenPermissionClaims`) and adds one claim per evaluated permission; anonymous callers get the default permissions. It records the evaluated principal in `HttpContext.Items["PermissionKit.Processed"]`; the marker only counts while `HttpContext.User` is that same instance.
- `AddClaimsTransformation()` → `PermissionClaimsTransformation` (idempotent alternative; ASP.NET Core runs transformations only for authenticated callers; also strips untrusted token claims).
- `[HasPermission("a:b", "c:d")]` (an `AuthorizeAttribute`): any one listed permission is enough; stacked attributes mean all are required. It validates its arguments at compile-time-of-use and builds the policy name `perm:a:b c:d` (space-separated: permissions can't contain whitespace). `PermissionPolicyProvider` builds and caches those policies and defers other names; `PermissionRequirement`; `PermissionAuthorizationHandler` uses the claims when they were added for this very principal (or when token claims are trusted); otherwise (no middleware, middleware ran before authentication, a per-endpoint scheme swapped the user) it evaluates the caller itself, so the middleware is optional and a misordered one does not lock users out. Authenticated + missing permission → 403; anonymous + missing → 401.
- `AddAspNetCore()` registers authorization, replaces `IAuthorizationPolicyProvider` with `PermissionPolicyProvider` **chained to the host's own provider** (registered before it) and adds the handler. `AddClaimsTransformation()` likewise runs the host's existing `IClaimsTransformation` first.
- `ClaimsPrincipal` extensions: `GetPermissions()`, `HasPermission(Permission|string)`, `HasAnyPermission(params string[])` and `HasAnyPermission(IEnumerable<string>, claimType)`, each with an optional claim type.
- No controllers shipped; a `MapPermissionKitEndpoints()` group could come later.

---

## Custom store implementation (extension story)
1. Reference only `PermissionKit.Abstractions` (plus `PermissionKit` for the builder).
2. Implement any subset of `IResourceStore`, `IRolePermissionStore`, `IUserPermissionStore<TUserKey>`, `IDefaultPermissionStore`.
3. Register with `.AddXxxStore<T>()`. Stores can be mixed, e.g. EF for resources and Redis/Dapper/HTTP for user permissions.
4. Run the contract tests: subclass the abstract `StoreConformanceTests` (in `tests/PermissionKit.Tests`, 13 tests) and supply fresh stores, as `InMemoryStoreTests` and `EfStoreTests` do. A separate `*.Testing` package is not built.

## Migrations
The library ships none: the SQL depends on the provider, `TUserKey`, schema and table names.
- **Host `DbContext`:** call `ApplyPermissionKitConfiguration` in `OnModelCreating`, then `dotnet ef migrations add AddPermissionKit` as usual.
- **Standalone `PermissionKitDbContext<TUserKey>`:** the migrations live in the host project. Because the context is generic, `dotnet ef` needs the host's startup project (where it is registered) or an `IDesignTimeDbContextFactory<PermissionKitDbContext<TUserKey>>`, with `MigrationsAssembly` set to the host project.
- A new library version that changes the model needs the host to add a new migration.
- The tests and the sample use `EnsureCreated`. Nothing has been verified against SQL Server or PostgreSQL.

## Migrating AmarShohor (outline; still to do)
- Domain: `PolicyManager`, `RoleManager` (permission parts), `ResourceManager`, and `UserManager.UpdateUserPermissions` become thin adapters over the library managers, or are deleted. Role creation and deletion stay with ASP.NET Identity's `RoleManager<ApplicationRole>`; the library handles only role→permission mapping keyed by `ApplicationRole.Id` (string).
- `TUserKey = string` (`ApplicationUser.Id`).
- Move the `"[anonymous]"` user's permissions to `IDefaultPermissionStore`.
- EF: the new tables are **not** drop-in compatible with the old ones (Guid ids, normalized key columns). Let EF create the new tables, then copy the old data in a one-off migration step. If the old `RolePermission.RoleId` → AspNetRoles FK is wanted, add it host-side in `AppDbContext`.
- Replace `PolicyMiddleware` with `app.UsePermissionKit()`. Keep the `AppClaimTypes.Permission` value through `PermissionKitOptions.PermissionClaimType` so existing tokens and front-end checks keep working.
- Remove the duplicate `Permission`/`Policy` classes in `Domain/Identity` and `Core/Security/Authorization` once callers are switched (~30 controllers via `using` changes).
- The AmarShohor source is not on this machine, so the library was built from the behaviour described here rather than lifted from those files.

Files to lift logic from, for the integration: `PolicyManager.cs`, `ResourceManager.cs`, `RoleManager.cs`, `Permission.cs` (Domain/Identity); `Core/AmarShohor.Core/Security/Authorization/*`; `ClaimsPrincipalExtensions.cs`; `WebApi/Configurations/Middleware/PolicyMiddleware.cs`; `Storage/Identity/{Resource,ResourcePermission,RolePermission,UserPermission}.cs`.

---

## Implementation status
| Step | Scope | Status |
|---|---|---|
| 0 | Solution, `Directory.Build.props`, 4 `src` + 3 `tests` projects | Done |
| 1 | Abstractions + `Permission`/`PolicyResult` tests | Done |
| 2 | Core: managers, evaluator, caches, in-memory stores, builder, startup validator | Done |
| 3 | EF Core: entities, configuration, stores, unit of work, shared store contract tests on SQLite | Done |
| 4 | ASP.NET Core: middleware, `[HasPermission]`, handler, policy provider, extensions, TestServer tests | Done |
| 5 | READMEs, `samples/MinimalApi` (refuses to run outside Development), pack metadata | Done |
| 5b | Code-review hardening (7 high, most medium findings) | Done |
| 6 | Integrate into AmarShohor | Not started |

## Verification (as run)
- `dotnet build`: 0 errors. `dotnet test`: 200 tests pass (127 core, 35 EF/SQLite, 38 ASP.NET Core, incl. MVC controllers and a second authentication scheme). Tests run on .NET 10 only.
- `dotnet pack -c Release` produces the 4 `.nupkg` (+ symbols), each with its README. Abstractions depends only on DI abstractions; Core has no EF or ASP.NET dependency; the ASP.NET package adds only the `Microsoft.AspNetCore.App` framework reference.
- `samples/MinimalApi` was run and checked with curl: default permission lets anonymous callers read (200); anonymous without permission → 401; authenticated without → 403; granting through a role works and is revoked when the token loses the role; granting an unknown permission → 400; a non-admin on an admin endpoint → 403.

## MongoDB (`PermissionKit.MongoDb`)
Implemented and verified on MongoDB 7 (replica set and standalone; `tests/PermissionKit.MongoDb.Tests`, 43 tests incl. the shared store contract, concurrent writers, cascade, rollback, Guid keys, the sample app).
- One document per aggregate with permissions embedded; optimistic `Version` check with re-read and retry; indexes via `PermissionKitMongoInitializer` (no migrations).
- Unit of work uses a transaction when the server supports them (detected once through `hello`), otherwise runs directly; resource changes remove grants first, then change the resource (ordered, idempotent).
- Divergence from EF: granted permissions are returned lower-cased (resources keep declared casing).
- Not covered: MongoDB retryable-write edge cases under failover, sharded clusters, Atlas.
- Other databases: anything EF Core supports only needs a test project (MySQL is next, expect collation and index-length issues); Redis is not suitable as the source of truth.

## DynamoDB, Cosmos DB, RavenDB
Three more packages built by parallel agents from the Mongo template, each outside the solution for tests and verified by re-running the suites on local servers:
- `PermissionKit.DynamoDb` (27 tests, DynamoDB Local): four tables, one item per aggregate with embedded permissions, `Ver` conditional writes, strongly consistent reads, no GSIs; cap `MaxPermissionsPerItem` (400 KB); cascade scans the grant tables; unit of work runs directly with retry (no rollback). Not tried on real AWS.
- `PermissionKit.CosmosDb` (23 tests, vNext emulator under amd64 emulation): one container, `/pk` partition key (`res`, `r|role`, `u|user`, `default`), ETag concurrency, cascade is a cross-partition query (admin operation), no transactions across partitions. RU cost and a real account are unverified.
- `PermissionKit.RavenDb` (32 tests, RavenDB 7.2): ids are case-insensitive so role/user keys are percent-encoded; the unit of work is one session with one `SaveChanges` (real rollback); optimistic concurrency re-runs the unit of work; cascade uses a static index with `WaitForNonStaleResults`. Single unsecured node only.
- Shared limits: granted permissions come back lower-cased; a permission must belong to the resource named by its first segment (as the managers already require); NoSQL stores have no migrations (`Ensure...Async` helpers).

## Known limitations and open items
- Writes made directly to a registered store flush the whole policy cache (the stores are wrapped when they are added; the managers suppress the wrapper and invalidate precisely after commit). Writes that never go through those stores (raw SQL, another application) are not seen until the cache expires. Deleting a resource on the separate in-memory stores doesn't cascade (EF does, through its foreign keys).
- Wildcard expansion depends on the declared resources: clients reading `ClaimsPrincipal` claims see the expanded set, and `TrustTokenPermissionClaims` only matters for tokens you do not issue yourself.
- The distributed cache's per-user token expires after twice `CacheDuration`. A missing token (expired or evicted) is replaced by a fresh one on the next read, so entries written under the lost one never match again: the user's cached policy is rebuilt once (fails closed), other users are unaffected.
- Concurrent writers to the same role or user on EF: the unit of work retries a `DbUpdateException` (unique-index or concurrency conflict) up to `PermissionKitEfWriteOptions.MaxAttempts` times (default 5) with a short random pause, then throws the last one. Not retried when the caller opened the transaction.
- A single user-key type per container; keys must be unique across identity providers (the library does not know issuers).
- `PermissionKitDbContext<TUserKey>` uses one model per closed type (EF's model cache), so one `PermissionKitEfOptions` per type.
- **SQL Server 2022 is verified** (`tests/PermissionKit.EntityFrameworkCore.SqlServer.Tests`, outside the solution, needs a server: 21 tests incl. the store contract, lookups beyond the 2100-parameter limit, case-insensitive uniqueness, length limits, stale-update rejection, concurrent writers, retrying execution strategy; the sample also runs on it). **PostgreSQL 16 is verified too** (`tests/PermissionKit.EntityFrameworkCore.PostgreSql.Tests`, same 21 tests; its default collation is case-sensitive, which the lower-cased normalized columns are designed for).
- Apache-2.0 (`LICENSE`, package metadata). Repository URL set in `Directory.Build.props`.
