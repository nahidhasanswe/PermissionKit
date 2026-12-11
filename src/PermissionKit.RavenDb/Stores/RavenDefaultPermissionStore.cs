using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;
using PermissionKit.RavenDb.Documents;

namespace PermissionKit.RavenDb;

public sealed class RavenDefaultPermissionStore : IDefaultPermissionStore
{
    private readonly RavenSessionAccessor _accessor;

    public RavenDefaultPermissionStore(RavenSessionAccessor accessor) => _accessor = accessor;

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(CancellationToken ct = default) =>
        Grants.GetAsync(_accessor, Ids.Default);

    public Task SetPermissionsAsync(IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        Grants.SetAsync(_accessor, Ids.Default, "default", permissions, ct);
}
