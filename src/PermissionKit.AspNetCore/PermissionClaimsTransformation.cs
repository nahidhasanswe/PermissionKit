using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;

namespace PermissionKit.AspNetCore;

/// <summary>
/// Alternative to the middleware: adds the permission claims during authentication. Idempotent. ASP.NET Core only runs
/// claims transformation for successfully authenticated callers, so anonymous callers get no claims from it (the
/// authorization handler still evaluates their default permissions).
/// </summary>
public sealed class PermissionClaimsTransformation : IClaimsTransformation
{
    private readonly IPrincipalPermissionEvaluator _evaluator;
    private readonly PermissionKitOptions _options;
    private readonly IClaimsTransformation? _inner;

    // inner: the host's own transformation, if it had one; it runs first and keeps working.
    public PermissionClaimsTransformation(
        IPrincipalPermissionEvaluator evaluator, IOptions<PermissionKitOptions> options, IClaimsTransformation? inner = null)
    {
        _evaluator = evaluator;
        _options = options.Value;
        _inner = inner;
    }

    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (_inner is not null) principal = await _inner.TransformAsync(principal);

        var permissions = await _evaluator.EvaluateAsync(principal);
        if (!_options.TrustTokenPermissionClaims)
            PermissionClaims.RemoveAll(principal, _options.PermissionClaimType);
        PermissionClaims.AddMissing(principal, permissions, _options.PermissionClaimType);
        return principal;
    }
}
