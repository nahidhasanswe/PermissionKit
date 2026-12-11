# PermissionKit

Identity-agnostic permission management for .NET: resources with `resource:action.scope` permissions, grants to roles, users and everyone, policy evaluation with caching. It knows only a **user key** (any type you choose) and a **role key** (a string, your role id or name). It does not depend on ASP.NET Identity.

```csharp
services.AddPermissionKit<string>(o => o.CacheDuration = TimeSpan.FromMinutes(5))
        .AddInMemoryStores();                      // or .AddEntityFrameworkStores<MyDbContext>()
```

| You inject | For |
|---|---|
| `IResourceManager` | declare resources and their permissions (`SyncAsync` at startup) |
| `IRolePermissionManager` | set what a role may do |
| `IUserPermissionManager<TUserKey>` | set what a user may do |
| `IDefaultPermissionManager` | set what everyone (including anonymous callers) may do |
| `IPolicyEvaluator<TUserKey>` / `IPermissionChecker<TUserKey>` | evaluate or check a user's effective permissions |

Effective permissions are the union of the default (everyone), user and role permissions. Managers validate that every permission exists (validation, diff and write share one unit of work), then invalidate the cache: a role, default or resource change clears all cached policies, a user change clears that user's.

Optional wildcards (`o.ScopeWildcards.Enabled = true`): `order:all` then covers every permission of `order`, and `order:read.all` covers `order:read` with any scope. They are expanded when the policy is evaluated, using the resources declared in the store. Off by default.

Roles come from `IUserRoleResolver<TUserKey>` if you register one, otherwise from the principal's role claims.

## Custom stores

Implement the interfaces from `PermissionKit.Abstractions` and register them: `.AddResourceStore<T>()`, `.AddRolePermissionStore<T>()`, `.AddUserPermissionStore<T>()`, `.AddDefaultPermissionStore<T>()`, `.AddUserRoleResolver<T>()`. Later registrations replace earlier ones, so you can mix stores. Startup fails with a clear message if a required store is missing. See the `InMemory*` classes for a reference implementation.

Other packages: `PermissionKit.EntityFrameworkCore` (EF Core stores), `PermissionKit.AspNetCore` (`[HasPermission]`, middleware).
