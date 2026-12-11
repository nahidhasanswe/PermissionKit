using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PermissionKit.Abstractions;

namespace PermissionKit.EntityFrameworkCore;

public sealed class EfUserPermissionStore<TContext, TUserKey> : IUserPermissionStore<TUserKey>
    where TContext : DbContext
    where TUserKey : notnull
{
    private readonly TContext _db;

    public EfUserPermissionStore(TContext db) => _db = db;

    private IQueryable<PkUserPermission<TUserKey>> ForUser(TUserKey userId) =>
        _db.Set<PkUserPermission<TUserKey>>().Where(u => u.UserId.Equals(userId));

    public async Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(TUserKey userId, CancellationToken ct = default)
    {
        var rows = await ForUser(userId).AsNoTracking()
            .Select(u => new { u.Permission.Resource.Name, u.Permission.Action, u.Permission.Scope })
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(r => PkKeys.ToPermission(r.Name, r.Action, r.Scope)).ToList();
    }

    public async Task SetPermissionsAsync(TUserKey userId, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default)
    {
        PkLimits.EnsureFits(_db, typeof(PkUserPermission<TUserKey>), nameof(PkUserPermission<TUserKey>.UserId), userId as string, $"User key '{userId}'");
        PkTracking.DetachAll(_db); // read the current database state, not entities this scope loaded earlier
        var current = await ForUser(userId).Include(u => u.Permission).ToListAsync(ct).ConfigureAwait(false);
        await GrantSync.ApplyAsync(_db, current, u => u.Permission.NormalizedKey,
            id => new PkUserPermission<TUserKey> { Id = Guid.NewGuid(), UserId = userId, PermissionId = id },
            permissions, ct).ConfigureAwait(false);
    }

    public async Task RemoveAsync(TUserKey userId, CancellationToken ct = default)
    {
        PkTracking.DetachAll(_db); // read the current database state, not entities this scope loaded earlier
        var rows = await ForUser(userId).ToListAsync(ct).ConfigureAwait(false);
        if (rows.Count == 0) return;
        _db.RemoveRange(rows);
        await PkTracking.SaveAsync(_db, ct).ConfigureAwait(false);
    }
}
