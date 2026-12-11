# MinimalApi sample

A runnable ASP.NET Core minimal API that protects endpoints with PermissionKit. It shows:

- declaring resources and permissions at startup (`IResourceManager.SyncAsync`)
- a default permission for everyone, including anonymous callers (`order:read.everyone`)
- `[HasPermission]` on endpoints (any-of: `order:read.everyone` or `order:all`)
- granting permissions to roles and users at runtime through admin endpoints
- switching storage between SQLite, SQL Server and MongoDB without touching the rest of the code

> **Warning: the login in this sample is not real authentication.** `DevAuthHandler` trusts the `X-User` and `X-Roles` request headers, so anyone can claim to be anyone, and the app seeds an administrator called `admin`. It exists only so you can try permissions with `curl`. The app throws on startup unless `ASPNETCORE_ENVIRONMENT` is `Development`. In a real app use JWT bearer, cookies or another scheme that sets a `sub` claim (and role claims, if you use them).

## Run

```sh
dotnet run --project samples/MinimalApi
```

`Properties/launchSettings.json` sets the Development environment and listens on `http://localhost:5000`. Setting any other environment makes the app refuse to start.

> **macOS:** AirPlay Receiver listens on port 5000 and answers every request with `403`, so the `curl` commands below would never reach the sample. Turn AirPlay Receiver off in System Settings, or run the sample on another port and use it in the commands: `ASPNETCORE_URLS=http://localhost:5187 dotnet run --no-launch-profile --project samples/MinimalApi` (with `--no-launch-profile` you must also set `ASPNETCORE_ENVIRONMENT=Development`).

On every start the sample creates the schema (`EnsureCreated`; real apps use migrations) and seeds the `order` and `policy` resources, the default permission `order:read.everyone`, and the user `admin` with `policy:manage`.

### Choosing the database

SQLite is the default and writes `permissionkit-sample.db` in the working directory. Select another provider with configuration (command-line, environment variables or user secrets):

| Setting | Meaning |
|---|---|
| `Database:Provider` | `Sqlite` (default), `SqlServer` or `MongoDb` |
| `ConnectionStrings:PermissionKit` | Connection string. Optional for SQLite (default `Data Source=permissionkit-sample.db`); required for SQL Server and MongoDB |
| `Database:Name` | MongoDB database name (default `permissionkit_sample`) |

```sh
dotnet run --project samples/MinimalApi --Database:Provider=SqlServer \
  --ConnectionStrings:PermissionKit="Server=localhost;Database=pk;User Id=sa;Password=...;TrustServerCertificate=true"

dotnet run --project samples/MinimalApi --Database:Provider=MongoDb \
  --ConnectionStrings:PermissionKit="mongodb://localhost:27017/?replicaSet=rs0"
```

With MongoDB the sample sets `EnsureIndexesOnStartup = true` (MongoDB has no migrations). Transactions need a replica set; see the [MongoDB package README](https://github.com/nahidhasanswe/PermissionKit/blob/main/src/PermissionKit.MongoDb/README.md).

## Endpoints

| Method and path | Requires | Notes |
|---|---|---|
| `GET /me` | nothing | The caller's `sub` and effective permissions |
| `GET /orders` | `order:read.everyone` or `order:all` | Anonymous callers pass through the default permission |
| `DELETE /orders/{id}` | `order:delete` | |
| `PUT /admin/roles/{role}/permissions` | `policy:manage` | Body: JSON array of permissions; replaces the role's set |
| `PUT /admin/users/{userId}/permissions` | `policy:manage` | Body: JSON array of permissions; replaces the user's set |

Dev login headers: `X-User: <id>` signs the caller in (becomes the `sub` claim), `X-Roles: a,b` adds role claims. Without `X-User` the caller is anonymous. The admin endpoints return `204` on success and `400` with `{ "error": "..." }` for malformed or undeclared permissions.

## Walk-through

```sh
# 1. Anonymous may read: the default permission applies to everyone.
curl -i localhost:5000/orders                                   # 200

# 2. Anonymous without the permission: 401.
curl -i -X DELETE localhost:5000/orders/1                       # 401

# 3. Signed in but without the permission: 403.
curl -i -X DELETE -H 'X-User: bob' -H 'X-Roles: editor' localhost:5000/orders/1   # 403

# 4. The admin grants order:delete to the editor role.
curl -i -X PUT -H 'X-User: admin' -H 'Content-Type: application/json' \
  -d '["order:delete"]' localhost:5000/admin/roles/editor/permissions            # 204

# 5. Bob (role editor) can now delete.
curl -i -X DELETE -H 'X-User: bob' -H 'X-Roles: editor' localhost:5000/orders/1   # 200
curl -H 'X-User: bob' -H 'X-Roles: editor' localhost:5000/me                      # lists order:delete

# 6. Revoke: the next request is refused, no waiting for a cache or token to expire.
curl -i -X PUT -H 'X-User: admin' -H 'Content-Type: application/json' \
  -d '[]' localhost:5000/admin/roles/editor/permissions                          # 204
curl -i -X DELETE -H 'X-User: bob' -H 'X-Roles: editor' localhost:5000/orders/1   # 403

# 7. Unknown permissions are rejected.
curl -i -X PUT -H 'X-User: admin' -H 'Content-Type: application/json' \
  -d '["order:fly"]' localhost:5000/admin/roles/editor/permissions               # 400
```

You can grant to a single user the same way: `PUT /admin/users/bob/permissions`. Roles in this sample come from the `X-Roles` header (role claims); register an `IUserRoleResolver<TUserKey>` to load them from your own store instead.

## Using it as a template

The files that matter are `Program.cs` (registration, seeding, endpoints) and `DevAuth.cs` (replace with your authentication). Hosts with an existing `DbContext` call `modelBuilder.ApplyPermissionKitConfiguration<string>()` in `OnModelCreating` and pass their context type to `AddEntityFrameworkStores`. See the [root README](https://github.com/nahidhasanswe/PermissionKit#readme) for the overview and customization points.
