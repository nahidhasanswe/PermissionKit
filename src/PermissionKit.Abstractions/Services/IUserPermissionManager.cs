using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PermissionKit.Abstractions;

public interface IUserPermissionManager<TUserKey>
{
    Task<IReadOnlyCollection<Permission>> GetAsync(TUserKey userId, CancellationToken ct = default);
    /// <summary>Validates that every permission exists, then replaces the user's permissions.</summary>
    Task SetAsync(TUserKey userId, IEnumerable<Permission> permissions, CancellationToken ct = default);
    Task RemoveAsync(TUserKey userId, CancellationToken ct = default);
}
