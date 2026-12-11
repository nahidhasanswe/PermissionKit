using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PermissionKit.Abstractions;

/// <summary>Permissions granted to everyone, including anonymous callers.</summary>
public interface IDefaultPermissionStore
{
    Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(CancellationToken ct = default);
    Task SetPermissionsAsync(IReadOnlyCollection<Permission> permissions, CancellationToken ct = default);
}
