using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit.CosmosDb;

/// <summary>The single item of default permissions (partition <c>default</c>).</summary>
public sealed class CosmosDefaultPermissionStore : IDefaultPermissionStore
{
    private readonly PermissionKitCosmosContext _db;

    public CosmosDefaultPermissionStore(PermissionKitCosmosContext db) => _db = db;

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(CancellationToken ct = default) =>
        GrantWriter.GetAsync(_db, PermissionKitCosmosContext.DefaultPk, ct);

    public Task SetPermissionsAsync(IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        GrantWriter.SetAsync(_db, PermissionKitCosmosContext.DefaultPk, DocTypes.Default, null, permissions, ct);
}
