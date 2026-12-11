using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit.DynamoDb;

/// <summary>Role keys are compared exactly (case-sensitive), like the other stores.</summary>
public sealed class DynamoRolePermissionStore : IRolePermissionStore
{
    private readonly DynamoTables _db;

    public DynamoRolePermissionStore(DynamoTables db) => _db = db;

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(string roleKey, CancellationToken ct = default) =>
        GrantWriter.GetAsync(_db, _db.Roles, roleKey, ct);

    public async Task<IReadOnlyCollection<RolePermissions>> GetPermissionsAsync(IEnumerable<string> roleKeys, CancellationToken ct = default)
    {
        var items = await _db.BatchGetAsync(_db.Roles, roleKeys.Distinct(StringComparer.Ordinal), ct).ConfigureAwait(false);
        return items.Select(i => new RolePermissions(DynamoTables.S(i, DynamoTables.IdAttribute), GrantWriter.ToPermissions(GrantWriter.KeysOf(i)).ToList())).ToList();
    }

    public Task SetPermissionsAsync(string roleKey, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        GrantWriter.SetAsync(_db, _db.Roles, roleKey, permissions, ct);

    public Task RemoveRoleAsync(string roleKey, CancellationToken ct = default) => _db.DeleteAsync(_db.Roles, roleKey, ct);

    public async Task<IReadOnlyCollection<string>> ListRolesAsync(CancellationToken ct = default)
    {
        var items = await _db.ScanAsync(_db.Roles, ct, projection: DynamoTables.IdAttribute).ConfigureAwait(false);
        return items.Select(i => DynamoTables.S(i, DynamoTables.IdAttribute)).OrderBy(k => k, StringComparer.Ordinal).ToList();
    }
}
