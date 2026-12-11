# PermissionKit

Identity-agnostic permission management for .NET: resources with `resource:action` / `resource:action.scope` permissions, grants to roles, users and everyone, and policy evaluation with caching. It knows only a **user key** (any type you choose) and a **role key** (a string: your role id or name). It does not depend on ASP.NET Identity and does not own your users or roles.

This is the core package: the managers you write through, the evaluator and checker you read through, the memory and distributed policy caches, in-memory stores for tests, and the DI builder.

```sh
dotnet add package PermissionKit --prerelease
```

```
PermissionKit.Abstractions  ←  PermissionKit  ←  { AspNetCore, EntityFrameworkCore, MongoDb, DynamoDb, CosmosDb, RavenDb }
```

You also need a **store** to keep the data: one of the store packages listed under [Related packages](#related-packages), your own (see [Customization](#customization)), or `AddInMemoryStores()` for tests. For `[HasPermission]`, middleware and claims, add [`PermissionKit.AspNetCore`](https://www.nuget.org/packages/PermissionKit.AspNetCore).

## Quick start

```csharp
using Microsoft.Extensions.DependencyInjection;
using PermissionKit;
using PermissionKit.Abstractions;

// In a console app this needs the Microsoft.Extensions.DependencyInjection package; ASP.NET Core apps have it.
var services = new ServiceCollection();
services.AddPermissionKit<string>(o => o.CacheDuration = TimeSpan.FromMinutes(5))
        .AddInMemoryStores();                      // tests only; use a store package in production

await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var sp = scope.ServiceProvider;

// 1. Declare what can be protected.
await sp.GetRequiredService<IResourceManager>().SyncAsync(new[]
{
    new PermissionResource("order", new[]
    {
        Permission.Parse("order:read"),
        Permission.Parse("order:delete"),
    }),
});

// 2. Grant it.
await sp.GetRequiredService<IRolePermissionManager>()
        .SetAsync("admin", new[] { Permission.Parse("order:delete") });
await sp.GetRequiredService<IUserPermissionManager<string>>()
        .SetAsync("alice", new[] { Permission.Parse("order:read") });

// 3. Ask.
var checker = sp.GetRequiredService<IPermissionChecker<string>>();
bool can = await checker.HasPermissionAsync("alice", Permission.Parse("order:read"));   // true
```

Evaluating by user id alone does not know the user's roles unless an [`IUserRoleResolver<TUserKey>`](#role-sources) is registered, so only default and user grants apply there. Evaluating a `ClaimsPrincipal` also uses its role claims.

## How it works

| Concept | Meaning |
|---|---|
| **Resource** | A named thing you protect (`order`) and the permissions that can be granted on it. A permission must belong to a declared resource before it can be granted. |
| **Grant** | A permission given to a **role**, a **user**, or **everyone** (the *default* permissions, which anonymous callers get too). |
| **Effective permissions** | `default ∪ user ∪ roles`, expanded by wildcards when those are enabled. |

**Evaluation** (`IPolicyEvaluator<TUserKey>`):

1. For a `ClaimsPrincipal`, the [user-key accessor](#user-key-accessor) reads the key. No key (unauthenticated, missing or unparseable claim) means an anonymous caller, who gets the default permissions only.
2. The evaluator asks the [policy cache](#caching) for its version, then for a cached policy. A hit is served, unless the user's roles come from claims and those claims differ from the roles the cached policy was built from.
3. On a miss, it resolves the roles ([resolver or claims](#role-sources)), then loads default, user and role grants one after the other (EF-backed stores share one `DbContext`), and expands wildcards.
4. It stores the policy in the cache under the version it captured in step 2. If an invalidation happened meanwhile, the cache discards that write.

Evaluating by user id without a principal and without a role resolver skips the cache entirely, because the roles would be unknown and an incomplete policy must not be cached or served.

**Writes** (the managers) share one pattern: validate that every permission exists, diff against the current set, write only if something changed, all inside one `IPermissionKitUnitOfWork` so a concurrent resource change cannot slip in between. Then, after the commit, they [invalidate the cache](#caching).

## Features

### Managers

Inject these to change data. Always write through the managers rather than the stores: they validate, skip no-op writes, run atomically and invalidate the cache.

| You inject | For |
|---|---|
| `IResourceManager` | `CreateAsync`, `UpdateAsync`, `DeleteAsync`, `FindByNameAsync`, `ListAsync(search, offset, limit)`, `SyncAsync` |
| `IRolePermissionManager` | `GetAsync(roleKey)`, `SetAsync(roleKey, permissions)`, `RemoveRoleAsync(roleKey)` |
| `IUserPermissionManager<TUserKey>` | `GetAsync(userId)`, `SetAsync(userId, permissions)`, `RemoveAsync(userId)` |
| `IDefaultPermissionManager` | `GetAsync()`, `SetAsync(permissions)`: what everyone has, anonymous callers included |

`Set…` **replaces** the whole set. Passing an empty list clears it. Duplicates are ignored.

**`IResourceManager.SyncAsync`** makes the store match a list: it creates missing resources, updates changed ones and **deletes any resource not in the list** (which also removes the grants of its permissions). Call it at startup with your application's full resource list:

```csharp
public sealed class ResourceSeeder(IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IResourceManager>().SyncAsync(new[]
        {
            new PermissionResource("order", new[]
            {
                Permission.Parse("order:read"),
                Permission.Parse("order:read.everyone"),
                Permission.Parse("order:delete"),
            }),
            new PermissionResource("report", new[] { Permission.Parse("report:view") }),
        }, ct);
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
```

A resource name must be non-empty with no `:` or whitespace, and every permission must belong to its resource (`order:read` belongs to `order`).

```csharp
await roles.SetAsync("support", new[] { Permission.Parse("order:read") });   // IRolePermissionManager
await users.SetAsync(42, new[] { Permission.Parse("report:view") });         // IUserPermissionManager<int>
await defaults.SetAsync(new[] { Permission.Parse("order:read.everyone") });  // IDefaultPermissionManager
```

Invalid input (an undeclared permission, a blank role key, a malformed resource, a duplicate resource name) throws `PermissionValidationException`; its `InvalidPermissions` lists the offending permissions. A `null` argument throws `ArgumentNullException`.

### Evaluator and checker

```csharp
PolicyResult<string> policy = await evaluator.EvaluateAsync(User);       // ClaimsPrincipal, or a user key
policy.IsAnonymous;                                                      // true when no user key could be read
policy.Roles;                                                            // roles the policy was built from
policy.HasPermission(Permission.Parse("order:delete"));

bool ok  = await checker.HasPermissionAsync(User, Permission.Parse("order:delete"));
bool any = await checker.HasAnyPermissionAsync(User, new[] { "order:read", "order:delete" });
```

`IPolicyEvaluator<TUserKey>` returns the whole `PolicyResult<TUserKey>`; `IPermissionChecker<TUserKey>` is the convenience layer over it. `IPrincipalPermissionEvaluator` is a non-generic view (principal in, permissions out) used by the ASP.NET Core integration. Evaluators and managers are scoped.

### Role sources

PermissionKit never stores which role a user has. Roles come from one of two places:

- **`IUserRoleResolver<TUserKey>`** (yours, optional): when registered, it is the only source. It is asked on every cache miss, for principals and plain user ids alike, so role changes in your user system apply as soon as the cached policy is invalidated or expires.
- **Role claims**: when no resolver is registered, roles are read from the principal's `PermissionKitOptions.RoleClaimType` claims (default `ClaimTypes.Role`), from authenticated identities only. A cached policy is reused only while the caller's role claims still match the roles it was built from, so a new token with different roles is never answered from a stale entry.

```csharp
public sealed class MyRoleResolver(IMyUserDirectory directory) : IUserRoleResolver<int>
{
    public async Task<IReadOnlyCollection<string>> GetRolesAsync(int userId, CancellationToken ct = default) =>
        await directory.GetRoleNamesAsync(userId, ct);
}

services.AddPermissionKit<int>().AddUserRoleResolver<MyRoleResolver>();
```

`InMemoryUserRoleResolver<TUserKey>` (namespace `PermissionKit.InMemory`) is a settable test double.

### User-key accessor

`IUserKeyAccessor<TUserKey>` turns a `ClaimsPrincipal` into a user key. The default, `ClaimsUserKeyAccessor<TUserKey>`:

- looks at **authenticated identities only** (an unauthenticated identity that merely carries a `sub` claim is anonymous),
- reads `UserIdClaimType` (default `sub`) first, then `UserIdFallbackClaimType` (default `ClaimTypes.NameIdentifier`),
- converts the text with `string` as is, or the type's `TypeConverter` for `int`, `long`, `Guid` and similar,
- accepts only the **canonical text** of the converted value: for an `int` key, `"16"` works but `"0x10"`, `" 16"` and `"+16"` do not, so one user cannot be reached through several different `sub` values.

For any other shape, supply your own parser. It replaces the converter and the canonical-text check, so make it strict:

```csharp
services.AddPermissionKit<Guid>()
        .UseUserKeyParser((string value, out Guid id) => Guid.TryParseExact(value, "D", out id));
```

For full control over where the key comes from, implement `IUserKeyAccessor<TUserKey>` and register it with `AddUserKeyAccessor<T>()`.

### Wildcards

Off by default. Enable them and grant `order:all` instead of listing every permission:

```csharp
services.AddPermissionKit<string>(o => o.ScopeWildcards.Enabled = true);
```

`order:all` then covers every permission of `order`; `order:all.everyone` covers every action with scope `everyone`; `order:read.all` covers `order:read` with any scope (not the unscoped one). Wildcards never cross resources. They are **expanded when the policy is evaluated**, from the permissions declared on the resource, so a wildcard grant only ever yields declared permissions, and any resource change clears the cache. The wildcard names (`all` by default) and details are in the [Abstractions README](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit.Abstractions/README.md#options).

### In-memory stores

`AddInMemoryStores()` registers singleton stores that share one state object, so they behave like the real ones: removing a permission from a resource (or deleting the resource) removes every grant of it, and granting an undeclared permission is rejected. There is no persistence and no transaction. They are meant for tests and prototypes.

### Startup validator

`AddPermissionKit` registers a hosted service that checks, when the host starts, that these are registered: `IResourceStore`, `IRolePermissionStore`, `IUserPermissionStore<TUserKey>`, `IDefaultPermissionStore`, and an `IDistributedCache` if you called `AddDistributedCache()`. If something is missing, startup throws an `InvalidOperationException` that names it. A host that never starts (for example a bare `ServiceProvider` in a test) is not checked.

## Caching

Evaluated policies are cached per user for `CacheDuration` (default 10 minutes). Two implementations ship:

| | Memory (default) | Distributed |
|---|---|---|
| Registered by | `AddPermissionKit` | `.AddDistributedCache()` |
| Backed by | `IMemoryCache` | the host's `IDistributedCache` (Redis, SQL Server, ...), which must be registered |
| Scope | one process | shared by every instance |
| Class | `MemoryPolicyCache<TUserKey>` | `DistributedPolicyCache<TUserKey>` |

```csharp
services.AddStackExchangeRedisCache(o => o.Configuration = "localhost:6379");   // any IDistributedCache

services.AddPermissionKit<string>()
        .AddDistributedCache()                  // typed builder method: call it BEFORE the store call
        .AddUserRoleResolver<MyRoleResolver>()  // so are these
        .AddEntityFrameworkStores<AppDbContext>();   // store packages return the non-generic IPermissionKitBuilder
```

Store packages' `AddXxxStores(...)` return the non-generic `IPermissionKitBuilder`, which has none of the typed methods (`AddDistributedCache`, `AddUserRoleResolver`, `UseUserKeyParser`...). So put those first and the store call last.

### Version handshake

The evaluator takes the cache's **version** before it reads any grant, passes it to `GetAsync`, and passes it again to `SetAsync`. A write whose version is no longer current is dropped. This closes the race where a request loads old grants, an admin revokes and invalidates, and the request then caches the old grants.

- The memory cache keeps one counter that every invalidation bumps.
- The distributed cache's version is `generation.userToken`. The **generation** is part of every entry key; invalidating everything replaces it, so older entries are never read again. Invalidating one user deletes that user's entry **and** writes a fresh per-user **token**; each entry records the token that was current when its request began.

**Fails closed.** If the cache server evicts the generation or a user's token, a new one is created, and entries written under the lost value can never match again. The worst case is extra cache misses (more store reads), never a stale grant being served. A corrupt or old-format entry is a miss. `CacheDuration` of zero or less makes `SetAsync` store nothing.

### What invalidates what

| Change | Effect on the cache |
|---|---|
| Role permissions (`IRolePermissionManager.SetAsync`, `RemoveRoleAsync`), default permissions, any resource change (create, update, delete, sync) | clears **every** user's policy |
| User permissions (`IUserPermissionManager<TUserKey>.SetAsync`, `RemoveAsync`) | clears **that user's** policy |
| A write directly on a registered store (not through a manager) | clears **everything**, through the store wrappers (below) |
| A write outside the registered stores: raw SQL, another application, a store you did not register through the builder | **not seen**; policies stay cached until `CacheDuration` expires |

Managers invalidate only when something actually changed (a `Set` with the same permissions does nothing), except `RemoveRoleAsync` and `UserPermissionManager.RemoveAsync`, which always invalidate.

Behind this: every `AddXxxStore<T>()` call (and every store package) also calls `AddStoreCacheInvalidation`, which wraps the registered resource, role, user and default stores so that any write flushes the whole policy cache. The managers suppress these wrappers while they run and invalidate precisely after their transaction commits, so a user change does not flush every user. Invalidation after a commit uses `CancellationToken.None`: the write already happened, and cancelling the flush with the request would leave a revoked permission cached.

To turn caching off, set `CacheDuration = TimeSpan.Zero`; every evaluation then reads the stores.

## Custom cache

Implement `IPolicyCache<TUserKey>` (contract in the [Abstractions README](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit.Abstractions/README.md#writing-a-custom-cache)) and replace the registration **after** `AddPermissionKit`:

```csharp
using Microsoft.Extensions.DependencyInjection.Extensions;

services.AddPermissionKit<string>().AddEntityFrameworkStores<AppDbContext>();
services.Replace(ServiceDescriptor.Singleton<IPolicyCache<string>, MyCache>());
```

Rules:

- Register it as a **singleton**. The store-invalidation wrapper holds the cache for the application's lifetime, and a scoped cache would not be shared between requests.
- `GetVersionAsync` must be cheap and must change on every invalidation that could affect the user. `SetAsync` must **discard** a write whose version is no longer current.
- `InvalidateUserAsync` removes one user's entry; `InvalidateAllAsync` removes everything. Both are called after the commit, with `CancellationToken.None`.
- `SetAsync` must store nothing when `PermissionKitOptions.CacheDuration` is zero or less.
- A cache you cannot trust to stay consistent is worse than none: when in doubt, return a miss.

To check your implementation, add it to the `Caches()` list in [`PolicyCacheTests`](https://github.com/nahidhasanswe/PermissionKit/blob/main/tests/PermissionKit.Tests/PolicyCacheTests.cs); the tests there cover round trips, per-user and global invalidation, the "loaded before an invalidation is never served" race, and zero duration.

## Configuration reference

`services.AddPermissionKit<TUserKey>(o => ...)` configures `PermissionKitOptions` (from `PermissionKit.Abstractions`; details in the [Abstractions README](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit.Abstractions/README.md#options)). It is also bound through the options system, so `services.Configure<PermissionKitOptions>(...)` works.

| Option | Default | Meaning |
|---|---|---|
| `PermissionClaimType` | `"permission"` | Claim type added for each effective permission (ASP.NET Core integration). |
| `UserIdClaimType` | `"sub"` | Claim that holds the user key. |
| `UserIdFallbackClaimType` | `ClaimTypes.NameIdentifier` | Used when `UserIdClaimType` is absent. |
| `RoleClaimType` | `ClaimTypes.Role` | Claim that holds role keys (when no `IUserRoleResolver` is registered). |
| `CacheDuration` | 10 minutes | How long policies stay cached. `TimeSpan.Zero` disables caching. |
| `TrustTokenPermissionClaims` | `false` | Believe permission claims that arrive inside a token (ASP.NET Core integration). |
| `ScopeWildcards.Enabled` | `false` | Turns [wildcard](#wildcards) matching on. |
| `ScopeWildcards.ActionWildcard` | `"all"` | An action with this name covers every action of its resource. |
| `ScopeWildcards.ScopeWildcard` | `"all"` | A scope with this name covers every scope. |

## Customization

`AddPermissionKit<TUserKey>()` returns a `PermissionKitBuilder<TUserKey>`. Each call **replaces** any earlier registration of the same piece, so the last one wins and you can mix stores (for example EF Core for grants and a custom resource store).

| Builder method | Registers | Default lifetime |
|---|---|---|
| `AddResourceStore<T>()` | `IResourceStore` | scoped |
| `AddRolePermissionStore<T>()` | `IRolePermissionStore` | scoped |
| `AddUserPermissionStore<T>()` | `IUserPermissionStore<TUserKey>` | scoped |
| `AddDefaultPermissionStore<T>()` | `IDefaultPermissionStore` | scoped |
| `AddUserRoleResolver<T>()` | `IUserRoleResolver<TUserKey>` (optional) | scoped |
| `AddUnitOfWork<T>()` | `IPermissionKitUnitOfWork` (default: a no-op that just runs the work) | scoped |
| `AddUserKeyAccessor<T>()` | `IUserKeyAccessor<TUserKey>` | singleton |
| `UseUserKeyParser(parser)` | the default accessor with your `UserKeyParser<TUserKey>` | singleton |
| `AddDistributedCache()` | `DistributedPolicyCache<TUserKey>` instead of memory | singleton |
| `AddInMemoryStores()` | the four in-memory stores | singleton |

Every method except `AddInMemoryStores`, `AddDistributedCache` and `UseUserKeyParser` takes an optional `ServiceLifetime`. The four store methods also wrap the store for [cache invalidation](#caching). Write the stores against the interfaces and the rules in the [Abstractions README](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit.Abstractions/README.md#writing-a-custom-store); a store only reads and writes, and the managers do the rest. To replace the cache, see [Custom cache](#custom-cache).

```csharp
services.AddPermissionKit<Guid>(o => o.CacheDuration = TimeSpan.FromMinutes(2))
        .AddResourceStore<MyResourceStore>()
        .AddRolePermissionStore<MyRoleStore>()
        .AddUserPermissionStore<MyUserStore>()
        .AddDefaultPermissionStore<MyDefaultStore>()
        .AddUnitOfWork<MyUnitOfWork>();
```

## Behavior to know

- **One user-key type per container.** The managers, evaluator and caches are bound to one `TUserKey`; calling `AddPermissionKit` again with a different type throws `InvalidOperationException`.
- **User keys must be unique across your identity providers.** The key is the identity: if two providers can issue the same `sub` for different people, they share grants. Use a prefix or a provider-qualified key.
- **In-memory stores are for tests.** No persistence, no transactions, singleton state.
- **Validation errors are `PermissionValidationException`.** Check `InvalidPermissions` for what was rejected.
- **Anonymous is not an error.** An unauthenticated caller, or one whose key cannot be read, is evaluated with the default permissions only (`IsAnonymous`).
- **Invalidation after commit ignores cancellation.** It runs with `CancellationToken.None`, so a cancelled request cannot leave a revoked permission cached.
- **Direct store writes are safe but blunt.** They flush the whole cache. Prefer the managers.

## Related packages

- [`PermissionKit.Abstractions`](https://www.nuget.org/packages/PermissionKit.Abstractions): the contracts (`Permission`, stores, services, options).
- [`PermissionKit.AspNetCore`](https://www.nuget.org/packages/PermissionKit.AspNetCore): `[HasPermission]`, middleware, claims.
- Stores: [`EntityFrameworkCore`](https://www.nuget.org/packages/PermissionKit.EntityFrameworkCore), [`MongoDb`](https://www.nuget.org/packages/PermissionKit.MongoDb), [`DynamoDb`](https://www.nuget.org/packages/PermissionKit.DynamoDb), [`CosmosDb`](https://www.nuget.org/packages/PermissionKit.CosmosDb), [`RavenDb`](https://www.nuget.org/packages/PermissionKit.RavenDb).

Apache License 2.0.
