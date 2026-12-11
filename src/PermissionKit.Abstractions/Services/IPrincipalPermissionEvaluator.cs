using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace PermissionKit.Abstractions;

/// <summary>
/// Non-generic view of <see cref="IPolicyEvaluator{TUserKey}"/> for code (such as the ASP.NET Core integration) that only
/// has a <see cref="ClaimsPrincipal"/> and should not need to know the host's user-key type.
/// </summary>
public interface IPrincipalPermissionEvaluator
{
    Task<IReadOnlyCollection<Permission>> EvaluateAsync(ClaimsPrincipal principal, CancellationToken ct = default);
}
