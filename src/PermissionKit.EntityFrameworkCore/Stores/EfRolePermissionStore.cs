using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PermissionKit.Abstractions;

namespace PermissionKit.EntityFrameworkCore;

/// <summary>Role keys are compared with the database's collation.</summary>
public sealed class EfRolePermissionStore<TContext> : IRolePermissionStore where TContext : DbContext
{
    private readonly TContext _db;

    public EfRolePermissionStore(TContext db) => _db = db;

    private IQueryable<PkRolePermission> Grants => _db.Set<PkRolePermission>();

    public async Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(string roleKey, CancellationToken ct = default)
    {
        var rows = await Grants.AsNoTracking().Where(r => r.RoleKey == roleKey)
            .Select(r => new { r.Permission.Resource.Name, r.Permission.Action, r.Permission.Scope })
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(r => PkKeys.ToPermission(r.Name, r.Action, r.Scope)).ToList();
    }

    public async Task<IReadOnlyCollection<RolePermissions>> GetPermissionsAsync(IEnumerable<string> roleKeys, CancellationToken ct = default)
    {
        var found = new List<(string Role, Permission Permission)>();
        foreach (var chunk in roleKeys.Distinct().Chunk(PkKeys.InClauseChunk))
        {
            var part = chunk.ToList();
            var rows = await Grants.AsNoTracking().Where(r => part.Contains(r.RoleKey))
                .Select(r => new { r.RoleKey, r.Permission.Resource.Name, r.Permission.Action, r.Permission.Scope })
                .ToListAsync(ct).ConfigureAwait(false);
            found.AddRange(rows.Select(r => (r.RoleKey, PkKeys.ToPermission(r.Name, r.Action, r.Scope))));
        }

        return found.GroupBy(x => x.Role)
            .Select(g => new RolePermissions(g.Key, g.Select(x => x.Permission).ToList()))
            .ToList();
    }

    public async Task SetPermissionsAsync(string roleKey, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default)
    {
        PkLimits.EnsureFits(_db, typeof(PkRolePermission), nameof(PkRolePermission.RoleKey), roleKey, $"Role key '{roleKey}'");
        PkTracking.DetachAll(_db); // read the current database state, not entities this scope loaded earlier
        var current = await Grants.Include(r => r.Permission).Where(r => r.RoleKey == roleKey)
            .ToListAsync(ct).ConfigureAwait(false);
        await GrantSync.ApplyAsync(_db, current, r => r.Permission.NormalizedKey,
            id => new PkRolePermission { Id = Guid.NewGuid(), RoleKey = roleKey, PermissionId = id },
            permissions, ct).ConfigureAwait(false);
    }

    public async Task RemoveRoleAsync(string roleKey, CancellationToken ct = default)
    {
        PkTracking.DetachAll(_db); // read the current database state, not entities this scope loaded earlier
        var rows = await Grants.Where(r => r.RoleKey == roleKey).ToListAsync(ct).ConfigureAwait(false);
        if (rows.Count == 0) return;
        _db.RemoveRange(rows);
        await PkTracking.SaveAsync(_db, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyCollection<string>> ListRolesAsync(CancellationToken ct = default) =>
        await Grants.AsNoTracking().Select(r => r.RoleKey).Distinct().OrderBy(k => k).ToListAsync(ct).ConfigureAwait(false);
}
