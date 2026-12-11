# PermissionKit.AspNetCore

The ASP.NET Core integration of [PermissionKit](https://www.nuget.org/packages/PermissionKit): the `[HasPermission]` attribute, the authorization handler and dynamic policy provider behind it, the `UsePermissionKit()` middleware, an optional claims transformation, and `ClaimsPrincipal` helpers. It works with minimal APIs, MVC controllers and any authentication scheme you already use.

```sh
dotnet add package PermissionKit.AspNetCore --prerelease
```

You also need a store package (for example `PermissionKit.EntityFrameworkCore`) or `AddInMemoryStores()` for tests.

```
PermissionKit.Abstractions  ←  PermissionKit  ←  PermissionKit.AspNetCore  (+ Microsoft.AspNetCore.App framework reference)
```

PermissionKit does not authenticate anyone. Your app signs users in (JWT, cookies, ...); PermissionKit reads the user key (the `sub` claim, or `NameIdentifier`) and optional role claims from the resulting principal and decides what that user may do.

## Quick start

```csharp
builder.Services.AddAuthentication("Bearer").AddJwtBearer();      // your authentication, not PermissionKit's

builder.Services.AddPermissionKit<string>()
    .AddEntityFrameworkStores<AppDbContext>()                      // or MongoDb, DynamoDb, CosmosDb, RavenDb
    .AddAspNetCore();

var app = builder.Build();

app.UseAuthentication();
app.UsePermissionKit();      // after authentication, before authorization
app.UseAuthorization();

app.MapDelete("/orders/{id}", [HasPermission("order:delete")] (string id) => Results.Ok($"deleted {id}"));
app.Run();
```

Permissions must be declared and granted first, through the managers in `PermissionKit` (`IResourceManager.SyncAsync`, `IRolePermissionManager`, `IUserPermissionManager<TUserKey>`, `IDefaultPermissionManager`). See the [core README](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit/README.md) and the [MinimalApi sample](https://github.com/nahidhasanswe/PermissionKit/blob/main/samples/MinimalApi/Program.cs), which seeds resources and shows admin endpoints.

## How it works

```
request
  │
  ▼
UseAuthentication()   your scheme builds HttpContext.User from the token or cookie
  │
  ▼
UsePermissionKit()    evaluates the caller ONCE (cache or stores), then:
  │                   removes permission claims the token arrived with (unless trusted),
  │                   adds one claim per effective permission, marks this principal as processed
  ▼
UseAuthorization()    [HasPermission] -> policy "perm:..." -> PermissionAuthorizationHandler
  │                   checks the claims the middleware added
  │                   401 (anonymous) or 403 (signed in) when not satisfied
  ▼
your endpoint / controller action
```

- `AddAspNetCore()` registers authorization, a policy provider that builds `perm:...` policies on demand (every other policy name goes to the provider the host had), and `PermissionAuthorizationHandler`.
- Effective permissions are `default ∪ user ∪ roles` (see the core README). Anonymous callers get the default permissions only.
- Evaluation goes through the policy cache, so most requests do not touch the stores. See [Caching](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit/README.md#caching).

## Features

### `[HasPermission]`

```csharp
// any-of: one attribute with several permissions, ONE of them is enough
app.MapGet("/orders", [HasPermission("order:read.everyone", "order:all")] () => "orders");

// all-of: stacked attributes, EVERY attribute must pass
app.MapGet("/admin", () => "admin").RequireAuthorization(
    new HasPermissionAttribute("order:delete"),
    new HasPermissionAttribute("policy:manage"));
```

- Works on minimal API handlers (as an attribute or through `RequireAuthorization(...)`), controllers and actions. A class-level attribute and an action-level attribute **both** must pass; `[AllowAnonymous]` on an action overrides the class-level requirement.

```csharp
[ApiController, Route("orders")]
[HasPermission("order:read.everyone", "order:all")]       // class level: any of these
public class OrdersController : ControllerBase
{
    [HttpGet] public IActionResult List() => Ok();

    [HttpDelete("{id}")]
    [HasPermission("order:delete")]                         // class AND action must pass
    public IActionResult Delete(string id) => Ok();

    [HttpGet("admin")]
    [HasPermission("order:delete")]
    [HasPermission("policy:manage")]                        // several attributes: all of them
    public IActionResult Admin() => Ok();

    [HttpGet("public"), AllowAnonymous]
    public IActionResult Public() => Ok();
}
```

- `HasPermissionAttribute` derives from `AuthorizeAttribute`. Its constructor takes `params string[] anyOf`, requires at least one entry and throws `ArgumentException` for an invalid permission, so a typo fails at startup rather than at request time. Permissions are normalized with `Permission.Parse`.
- The attribute sets `Policy = "perm:" + permissions joined by a space`, for example `perm:order:read.everyone order:all`. You normally never see this name; it matters only if you write your own `IAuthorizationPolicyProvider`.
- Because it is an `AuthorizeAttribute`, you can set `AuthenticationSchemes` and `Roles` on it as usual.

### 401 vs 403

| Caller | Permission satisfied | Result |
|---|---|---|
| Signed in | yes | 200 |
| Signed in | no | **403** |
| Anonymous | yes, through the **default permissions** (for example `order:read.everyone` granted to everyone) | 200 |
| Anonymous | no | **401** |

The requirement does not demand an authenticated user by itself. Anonymous callers are evaluated like everyone else, so a permission you granted to everyone through `IDefaultPermissionManager` opens the endpoint to them. The 401/403 split comes from ASP.NET Core's default authorization result handler.

### `UsePermissionKit()` middleware

- Evaluates the caller **once per request** and adds one claim per effective permission (claim type `PermissionClaimType`, default `permission`). Controllers and endpoints can read them with `User.GetPermissions()`.
- **Replaces** permission claims the caller arrived with (for example from a JWT) with the stored permissions, unless `TrustTokenPermissionClaims` is `true`. This is what makes revocation immediate instead of waiting for the token to expire.
- Marks the processed principal in `HttpContext.Items["PermissionKit.Processed"]` (`PermissionKitMiddleware.ProcessedKey`). The marker only counts while `HttpContext.User` is still that same instance, so running the middleware twice does no extra work, and replacing the user afterwards invalidates the marker.
- Anonymous callers receive the default permissions as claims.

```csharp
app.MapGet("/me", (ClaimsPrincipal user) => new
{
    user = user.FindFirstValue("sub"),
    permissions = user.GetPermissions().Select(p => p.ToString()).OrderBy(p => p),
});
```

### Claims transformation instead of middleware

```csharp
builder.Services.AddPermissionKit<string>()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddAspNetCore()
    .AddClaimsTransformation();    // adds the claims during authentication; no UsePermissionKit() needed
```

- `PermissionClaimsTransformation` does the same replace-and-add work as the middleware, and is idempotent (claims already present are not added twice).
- ASP.NET Core only runs `IClaimsTransformation` for **successfully authenticated** callers, so anonymous callers get no claims from it. `[HasPermission]` still honors the default permissions for them, because the handler evaluates anonymous callers itself.
- You can use both. Calling `AddClaimsTransformation()` twice registers it once.

### Chaining with what your host already registered

`AddAspNetCore()` and `AddClaimsTransformation()` replace `IAuthorizationPolicyProvider` and `IClaimsTransformation`, but they **keep the one registered before them and chain to it**:

- Policy names that are not `perm:...` (for example your `AddPolicy("tenant-acme", ...)` policies) go to your provider; if you had none, to the default one. Calling `AddAspNetCore()` twice does not chain to itself.
- Your claims transformation runs first, then PermissionKit's. ASP.NET Core's built-in no-op transformation is not chained.
- Order matters: register your own provider or transformation **after** them and you replace PermissionKit's, so `[HasPermission]` stops resolving. Register yours before, or wrap it.

```csharp
builder.Services.AddSingleton<IAuthorizationPolicyProvider, TenantPolicyProvider>();   // host's own, before
builder.Services.AddPermissionKit<string>().AddEntityFrameworkStores<AppDbContext>().AddAspNetCore();
```

### Without the middleware, misordered, or with another scheme

`[HasPermission]` never depends on the middleware. The handler trusts the claims only when they were added by the middleware **for this very principal**; otherwise it evaluates the caller itself (through the cache). So it still gives correct answers when:

- you did not call `UsePermissionKit()` at all (a per-request evaluation, so use the middleware if several endpoints or your own code also read the claims),
- `UsePermissionKit()` runs before `UseAuthentication()` (it then saw an anonymous user, and the user was replaced afterwards),
- an endpoint switches the authentication scheme, for example `[HasPermission("order:delete", AuthenticationSchemes = "Other")]`: the middleware only processed the default scheme's user, so the handler evaluates the user that endpoint authenticated. The default scheme's user does not count there.

In those cases the claims on `User` are not guaranteed to be present, so read them with `IPermissionChecker<TUserKey>` (see below) instead.

### Wildcard claims in tokens

With `o.ScopeWildcards.Enabled = true`, a granted `order:all` covers every permission of `order` (see the wildcard rules in the [Abstractions README](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit.Abstractions/README.md)). Two paths lead there:

- A wildcard **stored** as a grant (to a user or role) is expanded by the evaluator into the declared permissions and the claims, with no need to trust tokens.
- A wildcard claim that **arrives in a token** only counts when `TrustTokenPermissionClaims = true`; otherwise token claims are discarded like any other.

With wildcards disabled (the default), `order:all` is an ordinary permission and covers nothing else.

### `ClaimsPrincipal` extensions

Namespace `PermissionKit.AspNetCore`. They read permission **claims**, so they see what the middleware or transformation added (or what a trusted token carried), not the store.

| Method | Meaning |
|---|---|
| `GetPermissions(claimType = "permission")` | The principal's valid permission claims as a set. Unparseable values are skipped. |
| `HasPermission(Permission or string, claimType = "permission", wildcards = null)` | True when a claim equals the permission. Pass `options.ScopeWildcards` to let wildcard claims match. |
| `HasAnyPermission(IEnumerable<string>, claimType, wildcards = null)` | True when at least one matches. Unparseable strings are ignored. |
| `HasAnyPermission(params string[])` | Shortcut using the default claim type and no wildcards. |

```csharp
app.MapGet("/ui", (ClaimsPrincipal user, IOptions<PermissionKitOptions> options) => new
{
    // pass the configured claim type and wildcard settings so custom setups behave like [HasPermission]
    canDelete = user.HasPermission("order:delete", options.Value.PermissionClaimType, options.Value.ScopeWildcards),
    canManage = user.HasAnyPermission(new[] { "policy:manage", "order:all" },
                                      options.Value.PermissionClaimType, options.Value.ScopeWildcards),
});
```

If you changed `PermissionClaimType`, you must pass it to the helpers: the defaults assume `permission`.

## Configuration reference

`PermissionKitOptions`, configured with `AddPermissionKit<TUserKey>(o => ...)`. The options this package uses:

| Option | Default | Effect here |
|---|---|---|
| `PermissionClaimType` | `"permission"` | Claim type the middleware, transformation, handler and helpers use. |
| `UserIdClaimType` | `"sub"` | Claim read for the user key. |
| `UserIdFallbackClaimType` | `ClaimTypes.NameIdentifier` | Used when `UserIdClaimType` is absent. |
| `RoleClaimType` | `ClaimTypes.Role` | Claim read for role keys when no `IUserRoleResolver<TUserKey>` is registered. |
| `TrustTokenPermissionClaims` | `false` | `false`: token permission claims are removed and replaced by the stored ones. `true`: they are kept and believed (revocation then waits for the token to expire). |
| `ScopeWildcards` | disabled | `Enabled`, `ActionWildcard` (`"all"`), `ScopeWildcard` (`"all"`). Drives wildcard matching in the handler and helpers. |

`CacheDuration` (default 10 minutes) and the rest of the options are covered in the [Abstractions README](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit.Abstractions/README.md#options).

## Customization

### Custom claim types, user-key parser and role source

```csharp
builder.Services.AddPermissionKit<Guid>(o =>
{
    o.UserIdClaimType = "oid";                 // Entra ID object id instead of "sub"
    o.UserIdFallbackClaimType = "uid";
    o.RoleClaimType = "roles";
    o.PermissionClaimType = "perm";            // pass "perm" to the ClaimsPrincipal helpers too
})
.UseUserKeyParser((string value, out Guid id) => Guid.TryParse(value, out id))   // custom parsing of the user-key claim
.AddUserRoleResolver<DbRoleResolver>()         // roles from your database instead of role claims
.AddEntityFrameworkStores<AppDbContext>()
.AddAspNetCore();
```

- `AddUserRoleResolver<T>()` registers your `IUserRoleResolver<TUserKey>`; when present it is the only source of roles and role claims are ignored. `AddUserKeyAccessor<T>()` replaces user-key extraction entirely. Both are described in the core README.
- A principal whose user-key claim cannot be read or parsed is treated as **anonymous** (default permissions only).

### Custom 401/403 responses

The 401/403 decision is ASP.NET Core's, so customize it the standard way: register an `IAuthorizationMiddlewareResultHandler` and delegate everything you do not change.

```csharp
public sealed class JsonResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context,
                                  AuthorizationPolicy policy, PolicyAuthorizationResult result)
    {
        if (result.Forbidden)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "missing_permission" });
            return;
        }
        await _default.HandleAsync(next, context, policy, result);   // 401 challenge and success as usual
    }
}

builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, JsonResultHandler>();
```

For a 401 on a cookie scheme, the redirect or challenge comes from your authentication scheme's events.

### Per-endpoint authentication schemes

```csharp
app.MapGet("/partner/orders", () => "orders").RequireAuthorization(
    new HasPermissionAttribute("order:read.everyone") { AuthenticationSchemes = "ApiKey" });
```

The endpoint authenticates with `ApiKey` and the handler evaluates that user; the middleware's work on the default scheme's user is not used (see above).

### Imperative checks

Use `IPermissionChecker<TUserKey>` for decisions inside your code, such as per-resource rules that an attribute cannot express. It evaluates through the cache and does not depend on claims or the middleware.

```csharp
app.MapPost("/orders/{id}/ship", async (string id, ClaimsPrincipal user, IPermissionChecker<string> checker) =>
    await checker.HasPermissionAsync(user, Permission.Parse("order:ship"))
        ? Results.Ok($"shipped {id}")
        : Results.Forbid());
```

`HasPermissionAsync(userId, permission)`, `HasPermissionAsync(principal, permission)` and `HasAnyPermissionAsync(principal, string[])` are available. The user-key overload cannot see role claims, so without an `IUserRoleResolver` it ignores roles; prefer the principal overloads in request code.

## Behavior to know

- **Revocation timing.** With the defaults a revoked permission stops working as soon as the cache is invalidated. Writes made through the managers invalidate it immediately; the rest waits for `CacheDuration`. A token-borne permission survives until the token expires only if you set `TrustTokenPermissionClaims = true`. See [Caching](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit/README.md#caching).
- **One user-key type per container.** `AddPermissionKit<TUserKey>` is called once; a second call with a different key type throws.
- **Only authenticated identities count.** An identity that is not authenticated, even with a `sub` claim, is anonymous. Role claims are read only from authenticated identities.
- **Permissions are matched case-insensitively** (as `Permission` equality), and a `[HasPermission]` permission does not need to be declared on a resource to be used in an attribute; it simply never matches until someone is granted it.
- **Role claims are cached by role set.** A cached policy built from role claims is reused only while the caller's role claims are unchanged.

## Related packages

| Package | Use |
|---|---|
| [`PermissionKit`](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit/README.md) | Managers, evaluator, caching, wildcards, builder. Required. |
| [`PermissionKit.Abstractions`](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit.Abstractions/README.md) | Contracts and the full options reference. |
| [`PermissionKit.EntityFrameworkCore`](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit.EntityFrameworkCore/README.md) | SQL stores through EF Core. |
| `PermissionKit.MongoDb`, `PermissionKit.DynamoDb`, `PermissionKit.CosmosDb`, `PermissionKit.RavenDb` | Other store packages. |
