using System;
using Microsoft.EntityFrameworkCore;
using PermissionKit.Abstractions;

namespace PermissionKit.EntityFrameworkCore;

/// <summary>
/// Rejects values the database column cannot hold with a <see cref="PermissionValidationException"/>, before the
/// transaction starts. SQLite ignores column lengths, but SQL Server and PostgreSQL fail the write.
/// </summary>
internal static class PkLimits
{
    public static void EnsureFits(DbContext db, Type entity, string property, string? value, string what)
    {
        var max = db.Model.FindEntityType(entity)?.FindProperty(property)?.GetMaxLength();
        if (max is not null && value is not null && value.Length > max)
            throw new PermissionValidationException($"{what} is longer than the {max} characters the database column allows.");
    }

    public static void EnsureResourceFits(DbContext db, PermissionResource resource)
    {
        EnsureFits(db, typeof(PkResource), nameof(PkResource.Name), resource.Name, $"Resource name '{resource.Name}'");
        foreach (var permission in resource.Permissions)
        {
            EnsureFits(db, typeof(PkResourcePermission), nameof(PkResourcePermission.Action), permission.Action, $"Action of '{permission}'");
            EnsureFits(db, typeof(PkResourcePermission), nameof(PkResourcePermission.Scope), permission.Scope, $"Scope of '{permission}'");
        }
    }
}
