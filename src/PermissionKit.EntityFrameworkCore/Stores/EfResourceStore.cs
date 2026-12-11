using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PermissionKit.Abstractions;

namespace PermissionKit.EntityFrameworkCore;

public sealed class EfResourceStore<TContext> : IResourceStore where TContext : DbContext
{
    private readonly TContext _db;

    public EfResourceStore(TContext db) => _db = db;

    private IQueryable<PkResource> Resources => _db.Set<PkResource>();

    public async Task<PermissionResource?> FindByNameAsync(string name, CancellationToken ct = default)
    {
        var key = PkKeys.Normalize(name);
        var row = await Resources.AsNoTracking().Include(r => r.Permissions)
            .FirstOrDefaultAsync(r => r.NormalizedName == key, ct).ConfigureAwait(false);
        return row is null ? null : PkKeys.ToResource(row);
    }

    public async Task<IReadOnlyList<PermissionResource>> ListAsync(string? search, int offset, int limit, CancellationToken ct = default)
    {
        var query = Resources.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var key = PkKeys.Normalize(search);
            query = query.Where(r => r.NormalizedName.Contains(key));
        }

        var rows = await query.OrderBy(r => r.NormalizedName).Skip(offset).Take(limit)
            .Include(r => r.Permissions).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(PkKeys.ToResource).ToList();
    }

    public async Task CreateAsync(PermissionResource resource, CancellationToken ct = default)
    {
        PkLimits.EnsureResourceFits(_db, resource);
        var row = new PkResource
        {
            Id = Guid.NewGuid(),
            Name = resource.Name,
            NormalizedName = PkKeys.Normalize(resource.Name),
            ConcurrencyStamp = Guid.NewGuid(),
        };
        foreach (var permission in new HashSet<Permission>(resource.Permissions))
            row.Permissions.Add(PkKeys.NewResourcePermission(permission));

        _db.Add(row);
        await PkTracking.SaveAsync(_db, ct).ConfigureAwait(false);
    }

    public async Task UpdateAsync(PermissionResource resource, CancellationToken ct = default)
    {
        PkLimits.EnsureResourceFits(_db, resource);
        PkTracking.DetachAll(_db); // read the current database state, not entities this scope loaded earlier
        var key = PkKeys.Normalize(resource.Name);
        var row = await Resources.Include(r => r.Permissions).FirstOrDefaultAsync(r => r.NormalizedName == key, ct)
            .ConfigureAwait(false) ?? throw new InvalidOperationException($"Resource '{resource.Name}' does not exist.");

        var diff = PermissionDiff.Compute(row.Permissions.Select(p => Permission.Parse(p.NormalizedKey)), resource.Permissions);
        var removeKeys = diff.ToRemove.Select(PkKeys.Of).ToHashSet();
        var changed = !diff.IsEmpty || !string.Equals(row.Name, resource.Name, StringComparison.Ordinal);

        // Removing a permission also removes every grant of it (FK cascade).
        _db.RemoveRange(row.Permissions.Where(p => removeKeys.Contains(p.NormalizedKey)).ToList());
        foreach (var permission in diff.ToAdd)
        {
            var added = PkKeys.NewResourcePermission(permission);
            added.ResourceId = row.Id;
            _db.Add(added);
        }

        // The comparison above ignores case; keep the stored casing in step with what the caller declared.
        var declared = resource.Permissions.GroupBy(PkKeys.Of).ToDictionary(g => g.Key, g => g.First());
        foreach (var existing in row.Permissions.Where(p => !removeKeys.Contains(p.NormalizedKey)))
        {
            var wanted = declared[existing.NormalizedKey];
            var scope = wanted.Scope ?? string.Empty;
            if (existing.Action == wanted.Action && existing.Scope == scope) continue;
            existing.Action = wanted.Action;
            existing.Scope = scope;
            changed = true;
        }

        if (!changed) return; // nothing to write, and no reason to bump the concurrency stamp

        row.Name = resource.Name;
        row.ConcurrencyStamp = Guid.NewGuid();
        await PkTracking.SaveAsync(_db, ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string name, CancellationToken ct = default)
    {
        PkTracking.DetachAll(_db); // read the current database state, not entities this scope loaded earlier
        var key = PkKeys.Normalize(name);
        var row = await Resources.FirstOrDefaultAsync(r => r.NormalizedName == key, ct).ConfigureAwait(false);
        if (row is null) return;

        // The database cascades to the resource's permissions and from there to every role/user/default grant.
        _db.Remove(row);
        await PkTracking.SaveAsync(_db, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyCollection<Permission>> FindPermissionsAsync(IEnumerable<Permission> permissions, CancellationToken ct = default)
    {
        var requested = new HashSet<Permission>(permissions);
        var keys = requested.Select(PkKeys.Of).Distinct().ToList();
        var found = new HashSet<string>();
        foreach (var chunk in keys.Chunk(PkKeys.InClauseChunk))
        {
            var part = chunk.ToList();
            var rows = await _db.Set<PkResourcePermission>().AsNoTracking()
                .Where(p => part.Contains(p.NormalizedKey)).Select(p => p.NormalizedKey)
                .ToListAsync(ct).ConfigureAwait(false);
            found.UnionWith(rows);
        }
        return requested.Where(p => found.Contains(PkKeys.Of(p))).ToList();
    }
}
