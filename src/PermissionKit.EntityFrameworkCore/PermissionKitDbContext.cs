using Microsoft.EntityFrameworkCore;

namespace PermissionKit.EntityFrameworkCore;

/// <summary>Standalone context for hosts that keep PermissionKit data in its own database.</summary>
public class PermissionKitDbContext<TUserKey> : DbContext where TUserKey : notnull
{
    private readonly PermissionKitEfOptions _efOptions;

    public PermissionKitDbContext(DbContextOptions<PermissionKitDbContext<TUserKey>> options, PermissionKitEfOptions? efOptions = null)
        : base(options)
    {
        _efOptions = efOptions ?? new PermissionKitEfOptions();
    }

    public DbSet<PkResource> Resources => Set<PkResource>();
    public DbSet<PkResourcePermission> ResourcePermissions => Set<PkResourcePermission>();
    public DbSet<PkRolePermission> RolePermissions => Set<PkRolePermission>();
    public DbSet<PkUserPermission<TUserKey>> UserPermissions => Set<PkUserPermission<TUserKey>>();
    public DbSet<PkDefaultPermission> DefaultPermissions => Set<PkDefaultPermission>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyPermissionKitConfiguration<TUserKey>(_efOptions);
    }
}
