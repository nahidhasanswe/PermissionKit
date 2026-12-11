# PermissionKit.Abstractions

The contracts of [PermissionKit](https://www.nuget.org/packages/PermissionKit): the `Permission` model, the store interfaces, the service interfaces and the options. It has no package dependencies.

Reference this package alone when you write a **custom store** (for example Dapper, Redis or an HTTP service). Implement any of `IResourceStore`, `IRolePermissionStore`, `IUserPermissionStore<TUserKey>`, `IDefaultPermissionStore` and register it through the builder in the `PermissionKit` package.

```csharp
var p = Permission.Parse("order:read.everyone");   // resource "order", action "read", scope "everyone"
p.ToString();                                       // "order:read.everyone"
Permission.TryParse("order:all", out var all);      // scope is optional
```

A permission is `resource:action` or `resource:action.scope`. Comparison is case-insensitive.
