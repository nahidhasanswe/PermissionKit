using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit;

public sealed class PrincipalPermissionEvaluator<TUserKey> : IPrincipalPermissionEvaluator where TUserKey : notnull
{
    private readonly IPolicyEvaluator<TUserKey> _evaluator;

    public PrincipalPermissionEvaluator(IPolicyEvaluator<TUserKey> evaluator) => _evaluator = evaluator;

    public async Task<IReadOnlyCollection<Permission>> EvaluateAsync(ClaimsPrincipal principal, CancellationToken ct = default) =>
        (await _evaluator.EvaluateAsync(principal, ct).ConfigureAwait(false)).Permissions;
}
