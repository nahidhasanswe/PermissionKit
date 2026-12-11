using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit;

public sealed class PermissionChecker<TUserKey> : IPermissionChecker<TUserKey> where TUserKey : notnull
{
    private readonly IPolicyEvaluator<TUserKey> _evaluator;

    public PermissionChecker(IPolicyEvaluator<TUserKey> evaluator) => _evaluator = evaluator;

    public async Task<bool> HasPermissionAsync(TUserKey userId, Permission permission, CancellationToken ct = default) =>
        (await _evaluator.EvaluateAsync(userId, ct).ConfigureAwait(false)).HasPermission(permission);

    public async Task<bool> HasPermissionAsync(ClaimsPrincipal principal, Permission permission, CancellationToken ct = default) =>
        (await _evaluator.EvaluateAsync(principal, ct).ConfigureAwait(false)).HasPermission(permission);

    public async Task<bool> HasAnyPermissionAsync(ClaimsPrincipal principal, string[] permissions, CancellationToken ct = default) =>
        (await _evaluator.EvaluateAsync(principal, ct).ConfigureAwait(false)).HasAnyPermission(permissions);
}
