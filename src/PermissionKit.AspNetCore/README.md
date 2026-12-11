# PermissionKit.AspNetCore

ASP.NET Core integration for [PermissionKit](https://www.nuget.org/packages/PermissionKit).

```csharp
services.AddPermissionKit<string>()
        .AddEntityFrameworkStores<AppDbContext>()
        .AddAspNetCore();

app.UseAuthentication();
app.UsePermissionKit();     // adds the caller's permissions as claims
app.UseAuthorization();

app.MapDelete("/orders/{id}", [HasPermission("order:delete")] (string id) => ...);
```

- `[HasPermission("a:b", "c:d")]`: any one of the listed permissions is enough. Stack several attributes to require all of them. Works on controllers, actions and minimal APIs.
- Authenticated callers lacking the permission get **403**; anonymous callers get **401**, unless the default permissions already satisfy the requirement.
- `UsePermissionKit()` evaluates the caller once per request and adds a `permission` claim per permission (change the type with `PermissionKitOptions.PermissionClaimType`). Without it, `[HasPermission]` still works: it evaluates the caller itself.
- `AddClaimsTransformation()` is an alternative to the middleware. ASP.NET Core only runs it for authenticated callers.
- Permission claims that arrive in a token are **ignored by default**: the middleware replaces them with the permissions from the stores, so a revoked permission stops working immediately. Set `PermissionKitOptions.TrustTokenPermissionClaims = true` to believe them instead (revocation then waits for the token to expire). With `ScopeWildcards.Enabled`, a wildcard claim such as `order:all` in a token also satisfies `[HasPermission("order:delete")]`; pass `options.ScopeWildcards` to the `ClaimsPrincipal` helpers to get the same in your own code.
- `AddAspNetCore()` and `AddClaimsTransformation()` keep a policy provider or claims transformation you registered **before** them and chain to it. Register your own after them and you replace PermissionKit's.
- `UsePermissionKit()` should run after `UseAuthentication()`. If it runs earlier, or an endpoint switches the authentication scheme, `[HasPermission]` still works: the handler evaluates the user it actually sees.
- `ClaimsPrincipal` extensions: `GetPermissions()`, `HasPermission(...)`, `HasAnyPermission(...)`.

PermissionKit needs a user-key claim (`sub`, or `NameIdentifier`) and, optionally, role claims from your authentication. The user-key claim types are configurable.
