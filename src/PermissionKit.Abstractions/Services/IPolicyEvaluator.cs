using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace PermissionKit.Abstractions;

public interface IPolicyEvaluator<TUserKey>
{
    Task<PolicyResult<TUserKey>> EvaluateAsync(TUserKey userId, CancellationToken ct = default);
    /// <summary>Resolves the user key from the principal; anonymous principals get default permissions only.</summary>
    Task<PolicyResult<TUserKey>> EvaluateAsync(ClaimsPrincipal principal, CancellationToken ct = default);
}
