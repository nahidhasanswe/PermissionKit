# PermissionKit.Abstractions

The contracts of [PermissionKit](https://www.nuget.org/packages/PermissionKit), an identity-agnostic permission library for .NET: the `Permission` model, the store, service and cache interfaces, and the options. **It has no package dependencies** (only the BCL), so you can reference it from a library without pulling in ASP.NET Core, EF Core or any database driver.

```sh
dotnet add package PermissionKit.Abstractions --prerelease
```

You normally do not install this package directly: `PermissionKit` and every store package already depend on it. Reference it on its own when you want to:

- write a **custom store** (Dapper, Redis, an HTTP service...) or a **custom cache**,
- depend on `IPermissionChecker<TUserKey>` or `IPolicyEvaluator<TUserKey>` from a class library without knowing how they are implemented.

```
PermissionKit.Abstractions  ←  PermissionKit  ←  { AspNetCore, EntityFrameworkCore, MongoDb, DynamoDb, CosmosDb, RavenDb }
```

## What PermissionKit models

| Concept | Meaning |
|---|---|
| **Resource** | A named thing you protect (`order`) and the permissions that can be granted on it. A permission must belong to a declared resource before it can be granted. |
| **Permission** | `resource:action` or `resource:action.scope`, for example `order:delete` or `order:read.everyone`. |
| **Grant** | A permission given to a **role**, to a **user**, or to **everyone** (the *default* permissions, anonymous callers included). |
| **Effective permissions** | `default ∪ user ∪ roles`. Computed by the evaluator and returned as a `PolicyResult<TUserKey>`. |

PermissionKit only knows a **user key** (any type: `string`, `int`, `long`, `Guid`...) and a **role key** (a `string`: your role id or name). It does not own users or roles.

## The `Permission` type

```csharp
var p = Permission.Parse("order:read.everyone");    // Resource "order", Action "read", Scope "everyone"
p.ToString();                                        // "order:read.everyone"
Permission.TryParse("order:all", out var all);       // the scope is optional
new Permission("order", "delete");                   // same as Parse("order:delete")
string s = p;                                        // implicit conversion to string
```

- Format: `resource:action` or `resource:action.scope`. `:` separates the resource, `.` separates the scope.
- Rules: the resource must be non-empty with no `:` or whitespace; the action must be non-empty with no `:`, `.` or whitespace; a scope, when present, must be non-empty with no `:` or whitespace (so a scope may contain dots).
- `Parse` throws `FormatException`, the constructor throws `ArgumentException`, `TryParse` returns `false`.
- Equality and hashing are **case-insensitive**; the original casing is kept (`ToString()` returns what you passed in). `==`, `!=` and `HashSet<Permission>` work as you expect.

## Models

| Type | Purpose |
|---|---|
| `PermissionResource(name, permissions)` | A resource and its declared permissions. |
| `RolePermissions(roleKey, permissions)` | The permissions granted to one role (returned by the batch role read). |
| `UserPermissions<TUserKey>(userId, permissions)` | The permissions granted directly to one user. |
| `PolicyResult<TUserKey>` | The result of an evaluation: `UserId`, `IsAnonymous`, `Roles`, `Permissions`, `HasPermission(Permission)`, `HasAnyPermission(params string[])` (unparseable strings are ignored). For value-type keys an anonymous caller has `UserId == default`, so check `IsAnonymous`, not `UserId == null`. |
| `PermissionWildcards` | Static matching helpers (`Covers`, `IsWildcardGrant`, `Expand`) behind the optional wildcard feature. |
| `PermissionValidationException` | Thrown by the managers for invalid input; `InvalidPermissions` lists the offending permissions (for example ones that are not declared on any resource). |

## Stores: where data lives (you implement these)

Stores are thin persistence contracts. Business rules (validation, diffing, cache invalidation, atomicity) live in the managers in `PermissionKit`, so a store only has to read and write.

| Interface | Contract |
|---|---|
| `IResourceStore` | `FindByNameAsync`, `ListAsync(search, offset, limit)`, `CreateAsync`, `UpdateAsync` (replaces the permission list), `DeleteAsync` (must also remove the grants of its permissions), `FindPermissionsAsync` (returns the subset of the given permissions that exist). |
| `IRolePermissionStore` | `GetPermissionsAsync(roleKey)`, batch `GetPermissionsAsync(roleKeys)` (unknown roles may be omitted), `SetPermissionsAsync` (**replaces** the set), `RemoveRoleAsync`, `ListRolesAsync`. |
| `IUserPermissionStore<TUserKey>` | `GetPermissionsAsync`, `SetPermissionsAsync` (**replaces** the set), `RemoveAsync`. |
| `IDefaultPermissionStore` | `GetPermissionsAsync`, `SetPermissionsAsync` (**replaces** the set): permissions that everyone has, including anonymous callers. |
| `IUserRoleResolver<TUserKey>` | **Optional, supplied by your app**: `GetRolesAsync(userId)`. When registered, it is the source of a user's roles; otherwise roles come from the principal's role claims. |
| `IPermissionKitUnitOfWork` | `ExecuteAsync(work)`: lets the managers run validation, diff and write atomically. Stores that cannot be transactional may simply run the work (and retry on conflicts). |

## Services: what your app calls (implemented by `PermissionKit`)

| Interface | Use it to |
|---|---|
| `IResourceManager` | Declare resources: `CreateAsync`, `UpdateAsync`, `DeleteAsync`, `FindByNameAsync`, `ListAsync`, and `SyncAsync` (make the store match a list, usually at startup). |
| `IRolePermissionManager` | `GetAsync`, `SetAsync`, `RemoveRoleAsync` for a role. |
| `IUserPermissionManager<TUserKey>` | `GetAsync`, `SetAsync`, `RemoveAsync` for a user. |
| `IDefaultPermissionManager` | `GetAsync`, `SetAsync` for everyone. |
| `IPolicyEvaluator<TUserKey>` | `EvaluateAsync(userId)` or `EvaluateAsync(ClaimsPrincipal)` → `PolicyResult<TUserKey>`. |
| `IPermissionChecker<TUserKey>` | `HasPermissionAsync(userId or principal, permission)`, `HasAnyPermissionAsync(principal, permissions)`. |
| `IPrincipalPermissionEvaluator` | Non-generic view of the evaluator for code that only has a `ClaimsPrincipal` (used by the ASP.NET Core integration). |
| `IUserKeyAccessor<TUserKey>` | `TryGetUserKey(principal, out userId)`: how the user key is read from the caller's claims. |
| `IPolicyCache<TUserKey>` | The policy cache (see below). |

Always write through the **managers**, not the stores: they validate that permissions exist, skip no-op writes, run the write atomically and invalidate the cache.

## Options

`PermissionKitOptions` (configure with `AddPermissionKit<TUserKey>(o => ...)`):

| Option | Default | Meaning |
|---|---|---|
| `PermissionClaimType` | `"permission"` | Claim type added for each effective permission. |
| `UserIdClaimType` | `"sub"` | Claim that holds the user key. |
| `UserIdFallbackClaimType` | `ClaimTypes.NameIdentifier` | Used when `UserIdClaimType` is absent. |
| `RoleClaimType` | `ClaimTypes.Role` | Claim that holds role keys (when no `IUserRoleResolver` is registered). |
| `CacheDuration` | 10 minutes | How long evaluated policies stay cached. `TimeSpan.Zero` disables caching. |
| `TrustTokenPermissionClaims` | `false` | Believe permission claims that arrive inside a token. Off means revocation takes effect immediately. |
| `ScopeWildcards` | disabled | Optional wildcard matching, see below. |

`ScopeWildcardOptions` (`o.ScopeWildcards`):

| Option | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Turns wildcard matching on. |
| `ActionWildcard` | `"all"` | An action with this name covers every action of its resource. `null` or empty turns the rule off. |
| `ScopeWildcard` | `"all"` | A scope with this name covers every scope. `null` or empty turns the rule off. |

With wildcards enabled: `order:all` covers every permission of `order`; `order:all.everyone` covers every action with scope `everyone`; `order:read.all` covers `order:read` with any scope (not the unscoped one). Wildcards never cross resources.

## Writing a custom store

Implement the interfaces you need and register them through the builder in `PermissionKit` (`.AddResourceStore<T>()`, `.AddRolePermissionStore<T>()`, `.AddUserPermissionStore<T>()`, `.AddDefaultPermissionStore<T>()`, `.AddUnitOfWork<T>()`). A skeleton:

```csharp
public sealed class MyRoleStore : IRolePermissionStore
{
    private readonly IMyDatabase _db;                       // injected by DI (stores are scoped by default)
    public MyRoleStore(IMyDatabase db) => _db = db;

    public async Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(string roleKey, CancellationToken ct = default) =>
        (await _db.LoadAsync(roleKey, ct)).Select(Permission.Parse).ToList();

    public async Task<IReadOnlyCollection<RolePermissions>> GetPermissionsAsync(IEnumerable<string> roleKeys, CancellationToken ct = default)
    {
        var result = new List<RolePermissions>();
        foreach (var role in roleKeys.Distinct())
        {
            var granted = await GetPermissionsAsync(role, ct);
            if (granted.Count > 0) result.Add(new RolePermissions(role, granted));   // unknown roles may be omitted
        }
        return result;
    }

    public Task SetPermissionsAsync(string roleKey, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        _db.ReplaceAsync(roleKey, permissions.Select(p => p.ToString()).ToList(), ct);   // replace, not merge

    public Task RemoveRoleAsync(string roleKey, CancellationToken ct = default) => _db.DeleteAsync(roleKey, ct);
    public Task<IReadOnlyCollection<string>> ListRolesAsync(CancellationToken ct = default) => _db.ListKeysAsync(ct);
}
```

Rules every store should follow:

- `Set…` **replaces** the whole set. The managers compute the diff and skip the call when nothing changed.
- Compare permissions case-insensitively (use `Permission` equality), and keep role keys exactly as given.
- Deleting a resource, or removing a permission from it (`UpdateAsync`), must also remove every grant of that permission.
- Be safe for concurrent writers (a version check or conditional write); if you cannot be transactional, make the work idempotent.
- Run `StoreConformanceTests` (in the repository's `tests/PermissionKit.Tests`) against your store: it is the same contract suite used by the in-memory, EF Core and NoSQL stores.

## Writing a custom cache

`IPolicyCache<TUserKey>` stores evaluated policies. Its one subtle rule is the **version** handshake:

1. The evaluator calls `GetVersionAsync(userId)` **before** it loads a policy from the stores.
2. It passes that version to `GetAsync` and, after loading, to `SetAsync`.
3. If an invalidation happened in between, `SetAsync` must discard the write (or store it where nobody reads it), so a policy built from data that has since been revoked is never served.

`InvalidateUserAsync` removes one user's entry; `InvalidateAllAsync` removes everything. Respect `PermissionKitOptions.CacheDuration` (zero means do not cache) and register your cache as a **singleton**. See the [caching section of the PermissionKit README](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit/README.md#caching) for the built-in memory and distributed implementations and how to register yours.

## Related packages

- [`PermissionKit`](https://www.nuget.org/packages/PermissionKit): managers, evaluation, caching, in-memory stores, DI builder.
- [`PermissionKit.AspNetCore`](https://www.nuget.org/packages/PermissionKit.AspNetCore): `[HasPermission]`, middleware, claims.
- Stores: [`EntityFrameworkCore`](https://www.nuget.org/packages/PermissionKit.EntityFrameworkCore), [`MongoDb`](https://www.nuget.org/packages/PermissionKit.MongoDb), [`DynamoDb`](https://www.nuget.org/packages/PermissionKit.DynamoDb), [`CosmosDb`](https://www.nuget.org/packages/PermissionKit.CosmosDb), [`RavenDb`](https://www.nuget.org/packages/PermissionKit.RavenDb).

Apache License 2.0.
