# PermissionKit.EntityFrameworkCore

EF Core stores for [PermissionKit](https://www.nuget.org/packages/PermissionKit). The tables have no foreign keys to your user or role tables.

**In your existing DbContext**

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    base.OnModelCreating(modelBuilder);
    modelBuilder.ApplyPermissionKitConfiguration<string>(new PermissionKitEfOptions { Schema = "auth" });
}

services.AddPermissionKit<string>().AddEntityFrameworkStores<AppDbContext>();
```

**Or a separate database**

```csharp
services.AddDbContext<PermissionKitDbContext<string>>(o => o.UseSqlServer(connectionString));
services.AddPermissionKit<string>().AddEntityFrameworkStores<PermissionKitDbContext<string>>();
```

Then create a migration in your context as usual. Tables default to `PkResources`, `PkResourcePermissions`, `PkRolePermissions`, `PkUserPermissions` and `PkDefaultPermissions`; change them with `PermissionKitEfOptions.TableNames`. `TUserKey` can be `string`, `int`, `long` or `Guid`.

- Manager writes run in one transaction (`EfPermissionKitUnitOfWork`).
- Deleting a resource, or removing a permission from it, also removes every grant of that permission.
- Role and user keys are compared with your database's collation.
- Call `AddEntityFrameworkStores` after typed builder calls such as `AddDistributedCache()`; it returns the non-generic builder.
