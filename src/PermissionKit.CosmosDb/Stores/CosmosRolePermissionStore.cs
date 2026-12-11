using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Azure.Cosmos;
using PermissionKit.Abstractions;
using Permission = PermissionKit.Abstractions.Permission;

namespace PermissionKit.CosmosDb;

/// <summary>One item per role in its own logical partition (<c>r|roleKey</c>), so reads are 1 RU point reads. Role keys are case-sensitive.</summary>
public sealed class CosmosRolePermissionStore : IRolePermissionStore
{
    private readonly PermissionKitCosmosContext _db;

    public CosmosRolePermissionStore(PermissionKitCosmosContext db) => _db = db;

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(string roleKey, CancellationToken ct = default) =>
        GrantWriter.GetAsync(_db, PermissionKitCosmosContext.RolePk(roleKey), ct);

    public async Task<IReadOnlyCollection<RolePermissions>> GetPermissionsAsync(IEnumerable<string> roleKeys, CancellationToken ct = default)
    {
        var docs = await Task.WhenAll(roleKeys.Distinct().Select(k =>
            _db.ReadAsync<GrantDoc>(PermissionKitCosmosContext.GrantId, PermissionKitCosmosContext.RolePk(k), ct))).ConfigureAwait(false);
        return docs.Where(d => d is not null && d.Keys.Count > 0)
            .Select(d => new RolePermissions(d!.Key ?? d.Pk.Substring(2), GrantWriter.ToPermissions(d.Keys).ToList())).ToList();
    }

    public Task SetPermissionsAsync(string roleKey, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        GrantWriter.SetAsync(_db, PermissionKitCosmosContext.RolePk(roleKey), DocTypes.Role, roleKey, permissions, ct);

    public Task RemoveRoleAsync(string roleKey, CancellationToken ct = default) =>
        _db.DeleteAsync(PermissionKitCosmosContext.GrantId, PermissionKitCosmosContext.RolePk(roleKey), null, ct);

    /// <summary>A cross-partition query: an administrative call, not for the request path.</summary>
    public async Task<IReadOnlyCollection<string>> ListRolesAsync(CancellationToken ct = default)
    {
        var roles = await _db.QueryAsync<string>(
            new QueryDefinition("SELECT VALUE c.key FROM c WHERE c.type = 'role'"), null, ct).ConfigureAwait(false);
        return roles.OrderBy(k => k, StringComparer.Ordinal).ToList();
    }
}
