using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit.DynamoDb;

public sealed class DynamoDefaultPermissionStore : IDefaultPermissionStore
{
    private const string ItemId = "default";
    private readonly DynamoTables _db;

    public DynamoDefaultPermissionStore(DynamoTables db) => _db = db;

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(CancellationToken ct = default) =>
        GrantWriter.GetAsync(_db, _db.Defaults, ItemId, ct);

    public Task SetPermissionsAsync(IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        GrantWriter.SetAsync(_db, _db.Defaults, ItemId, permissions, ct);
}
