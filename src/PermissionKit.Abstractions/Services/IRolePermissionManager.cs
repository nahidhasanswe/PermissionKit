using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PermissionKit.Abstractions;

public interface IRolePermissionManager
{
    Task<IReadOnlyCollection<Permission>> GetAsync(string roleKey, CancellationToken ct = default);
    /// <summary>Validates that every permission exists, then replaces the role's permissions.</summary>
    Task SetAsync(string roleKey, IEnumerable<Permission> permissions, CancellationToken ct = default);
    Task RemoveRoleAsync(string roleKey, CancellationToken ct = default);
}
