using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;
using PermissionKit.RavenDb.Documents;
using Raven.Client.Documents;

namespace PermissionKit.RavenDb;

/// <summary>Role keys are compared exactly (case-sensitive): the document id percent-encodes anything but [a-z0-9-_.].</summary>
public sealed class RavenRolePermissionStore : IRolePermissionStore
{
    private readonly RavenSessionAccessor _accessor;

    public RavenRolePermissionStore(RavenSessionAccessor accessor) => _accessor = accessor;

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(string roleKey, CancellationToken ct = default) =>
        Grants.GetAsync(_accessor, Ids.Role(roleKey));

    public Task<IReadOnlyCollection<RolePermissions>> GetPermissionsAsync(IEnumerable<string> roleKeys, CancellationToken ct = default) =>
        _accessor.ReadAsync<IReadOnlyCollection<RolePermissions>>(async w =>
        {
            var result = new List<RolePermissions>();
            foreach (var chunk in roleKeys.Distinct().Chunk(1000))
            {
                var docs = await w.Session.LoadAsync<PkGrant>(chunk.Select(Ids.Role), ct).ConfigureAwait(false);
                result.AddRange(docs.Values.Where(d => d is not null).Select(d => new RolePermissions(d.Key, Grants.ToPermissions(d.Keys).ToList())));
            }
            return result;
        });

    public Task SetPermissionsAsync(string roleKey, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        Grants.SetAsync(_accessor, Ids.Role(roleKey), roleKey, permissions, ct);

    public Task RemoveRoleAsync(string roleKey, CancellationToken ct = default) =>
        _accessor.WriteAsync(async w =>
        {
            var id = Ids.Role(roleKey);
            var doc = await w.Session.LoadAsync<PkGrant>(id, ct).ConfigureAwait(false);
            w.TouchedGrantIds.Add(id);
            if (doc is not null) w.Session.Delete(doc);
        }, ct);

    /// <summary>Scans the id prefix (no index, never stale) and merges the roles touched by the current unit of work.</summary>
    public Task<IReadOnlyCollection<string>> ListRolesAsync(CancellationToken ct = default) =>
        _accessor.ReadAsync<IReadOnlyCollection<string>>(async w =>
        {
            var roles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var start = 0; ; start += 1024)
            {
                var page = (await w.Session.Advanced.LoadStartingWithAsync<PkGrant>(Ids.RolePrefix, start: start, pageSize: 1024, token: ct).ConfigureAwait(false)).ToList();
                foreach (var doc in page) roles[doc.Id] = doc.Key;
                if (page.Count < 1024) break;
            }
            foreach (var id in w.TouchedGrantIds.Where(i => i.StartsWith(Ids.RolePrefix, StringComparison.OrdinalIgnoreCase)))
            {
                var doc = await w.Session.LoadAsync<PkGrant>(id, ct).ConfigureAwait(false);
                if (doc is null) roles.Remove(id);
                else roles[id] = doc.Key;
            }
            return roles.Values.OrderBy(k => k, StringComparer.Ordinal).ToList();
        });
}
