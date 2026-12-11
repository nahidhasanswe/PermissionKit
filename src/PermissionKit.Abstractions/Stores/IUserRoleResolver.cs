using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PermissionKit.Abstractions;

/// <summary>Supplied by the host: PermissionKit does not own users or roles.</summary>
public interface IUserRoleResolver<TUserKey>
{
    /// <summary>Role keys (id or name, matching what the role store uses) for the user.</summary>
    Task<IReadOnlyCollection<string>> GetRolesAsync(TUserKey userId, CancellationToken ct = default);
}
