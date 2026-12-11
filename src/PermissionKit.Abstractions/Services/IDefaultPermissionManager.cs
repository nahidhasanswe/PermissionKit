using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PermissionKit.Abstractions;

/// <summary>Manages the permissions everyone has, including anonymous callers. Prefer it over writing the store directly.</summary>
public interface IDefaultPermissionManager
{
    Task<IReadOnlyCollection<Permission>> GetAsync(CancellationToken ct = default);

    /// <summary>Validates that every permission exists, replaces the default permissions, and invalidates cached policies.</summary>
    Task SetAsync(IEnumerable<Permission> permissions, CancellationToken ct = default);
}
