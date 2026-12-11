using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PermissionKit.Abstractions;

namespace PermissionKit.EntityFrameworkCore;

public sealed class EfDefaultPermissionStore<TContext> : IDefaultPermissionStore where TContext : DbContext
{
    private readonly TContext _db;

    public EfDefaultPermissionStore(TContext db) => _db = db;

    public async Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(CancellationToken ct = default)
    {
        var rows = await _db.Set<PkDefaultPermission>().AsNoTracking()
            .Select(d => new { d.Permission.Resource.Name, d.Permission.Action, d.Permission.Scope })
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(r => PkKeys.ToPermission(r.Name, r.Action, r.Scope)).ToList();
    }

    public async Task SetPermissionsAsync(IReadOnlyCollection<Permission> permissions, CancellationToken ct = default)
    {
        PkTracking.DetachAll(_db); // read the current database state, not entities this scope loaded earlier
        var current = await _db.Set<PkDefaultPermission>().Include(d => d.Permission).ToListAsync(ct).ConfigureAwait(false);
        await GrantSync.ApplyAsync(_db, current, d => d.Permission.NormalizedKey,
            id => new PkDefaultPermission { Id = Guid.NewGuid(), PermissionId = id },
            permissions, ct).ConfigureAwait(false);
    }
}
