using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace PermissionKit.Abstractions;

public interface IPermissionChecker<TUserKey>
{
    Task<bool> HasPermissionAsync(TUserKey userId, Permission permission, CancellationToken ct = default);
    Task<bool> HasPermissionAsync(ClaimsPrincipal principal, Permission permission, CancellationToken ct = default);
    Task<bool> HasAnyPermissionAsync(ClaimsPrincipal principal, string[] permissions, CancellationToken ct = default);
}
