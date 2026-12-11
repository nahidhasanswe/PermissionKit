using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace PermissionKit.EntityFrameworkCore;

/// <summary>
/// Keeps the change tracker honest after failures. A failed SaveChanges leaves its Added/Modified/Deleted entries tracked,
/// so every later save on the same (scoped) context would retry them and fail the same way. A rolled-back transaction
/// leaves entities whose original values (such as the concurrency stamp) no longer match the database. Only PermissionKit's
/// own entities are touched, never the host's.
/// </summary>
internal static class PkTracking
{
    private static bool IsPermissionKitEntity(EntityEntry entry)
    {
        var type = entry.Entity.GetType();
        return entry.Entity is PkResource or PkResourcePermission or PkRolePermission or PkDefaultPermission
            || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(PkUserPermission<>));
    }

    /// <summary>Forgets PermissionKit entities that have unsaved changes.</summary>
    public static void DetachPending(DbContext db) => Detach(db, e => e.State != EntityState.Unchanged);

    /// <summary>Forgets every tracked PermissionKit entity (after a rollback, nothing tracked can be trusted).</summary>
    public static void DetachAll(DbContext db) => Detach(db, _ => true);

    private static void Detach(DbContext db, Func<EntityEntry, bool> when)
    {
        foreach (var entry in db.ChangeTracker.Entries().Where(e => IsPermissionKitEntity(e) && when(e)).ToList())
            entry.State = EntityState.Detached;
    }

    public static async Task SaveAsync(DbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            DetachPending(db);
            throw;
        }
    }
}
