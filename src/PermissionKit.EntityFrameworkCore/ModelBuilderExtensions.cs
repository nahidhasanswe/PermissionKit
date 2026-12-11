using System;
using PermissionKit.EntityFrameworkCore;

namespace Microsoft.EntityFrameworkCore;

public static class PermissionKitModelBuilderExtensions
{
    internal const int NameMaxLength = 128;
    internal const int ActionMaxLength = 64;
    internal const int ScopeMaxLength = 64;
    internal const int KeyMaxLength = NameMaxLength + ActionMaxLength + ScopeMaxLength + 2;

    /// <summary>Adds PermissionKit's tables to the host's own model (call from <c>OnModelCreating</c>).</summary>
    public static ModelBuilder ApplyPermissionKitConfiguration<TUserKey>(
        this ModelBuilder modelBuilder, PermissionKitEfOptions? options = null)
        where TUserKey : notnull
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        options ??= new PermissionKitEfOptions();
        var names = options.TableNames;

        modelBuilder.Entity<PkResource>(b =>
        {
            b.ToTable(names.Resources, options.Schema);
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Name).IsRequired().HasMaxLength(NameMaxLength);
            b.Property(x => x.NormalizedName).IsRequired().HasMaxLength(NameMaxLength);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => x.NormalizedName).IsUnique();
            b.HasMany(x => x.Permissions).WithOne(x => x.Resource)
                .HasForeignKey(x => x.ResourceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PkResourcePermission>(b =>
        {
            b.ToTable(names.ResourcePermissions, options.Schema);
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Action).IsRequired().HasMaxLength(ActionMaxLength);
            b.Property(x => x.Scope).IsRequired().HasMaxLength(ScopeMaxLength);
            b.Property(x => x.NormalizedKey).IsRequired().HasMaxLength(KeyMaxLength);
            b.HasIndex(x => x.NormalizedKey).IsUnique();
        });

        modelBuilder.Entity<PkRolePermission>(b =>
        {
            b.ToTable(names.RolePermissions, options.Schema);
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.RoleKey).IsRequired().HasMaxLength(options.RoleKeyMaxLength);
            b.HasOne(x => x.Permission).WithMany().HasForeignKey(x => x.PermissionId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.RoleKey, x.PermissionId }).IsUnique();
        });

        modelBuilder.Entity<PkUserPermission<TUserKey>>(b =>
        {
            b.ToTable(names.UserPermissions, options.Schema);
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.UserId).IsRequired();
            if (typeof(TUserKey) == typeof(string)) b.Property(x => x.UserId).HasMaxLength(options.UserKeyMaxLength);
            b.HasOne(x => x.Permission).WithMany().HasForeignKey(x => x.PermissionId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.UserId, x.PermissionId }).IsUnique();
        });

        modelBuilder.Entity<PkDefaultPermission>(b =>
        {
            b.ToTable(names.DefaultPermissions, options.Schema);
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.HasOne(x => x.Permission).WithMany().HasForeignKey(x => x.PermissionId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.PermissionId).IsUnique();
        });

        return modelBuilder;
    }
}
