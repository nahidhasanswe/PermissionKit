using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PermissionKit.Abstractions;

public interface IUserPermissionStore<TUserKey>
{
    Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(TUserKey userId, CancellationToken ct = default);
    /// <summary>Replaces the user's permission set.</summary>
    Task SetPermissionsAsync(TUserKey userId, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default);
    Task RemoveAsync(TUserKey userId, CancellationToken ct = default);
}
