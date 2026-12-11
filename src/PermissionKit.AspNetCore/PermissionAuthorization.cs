using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;

namespace PermissionKit.AspNetCore;

/// <summary>Satisfied when the caller holds any one of <see cref="AnyOf"/>.</summary>
public sealed class PermissionRequirement : IAuthorizationRequirement
{
    public PermissionRequirement(IReadOnlyCollection<Permission> anyOf) => AnyOf = anyOf;

    public IReadOnlyCollection<Permission> AnyOf { get; }
}

/// <summary>
/// Authorizes from the permission claims the middleware added for this very principal. Otherwise (no middleware, or the
/// user was replaced after it ran) it evaluates the caller's policy itself, so authorization never depends on the
/// middleware being present. Claims the caller arrived with count only if
/// <see cref="PermissionKitOptions.TrustTokenPermissionClaims"/> is set.
/// </summary>
public sealed class PermissionAuthorizationHandler : AuthorizationHandler<PermissionRequirement>
{
    private readonly IPrincipalPermissionEvaluator _evaluator;
    private readonly PermissionKitOptions _options;

    public PermissionAuthorizationHandler(IPrincipalPermissionEvaluator evaluator, IOptions<PermissionKitOptions> options)
    {
        _evaluator = evaluator;
        _options = options.Value;
    }

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        var wildcards = _options.ScopeWildcards;
        var http = context.Resource as HttpContext;
        var claimsAreFromStore = http is not null
            && http.Items.TryGetValue(PermissionKitMiddleware.ProcessedKey, out var processed)
            && ReferenceEquals(processed, context.User);

        if (claimsAreFromStore || _options.TrustTokenPermissionClaims)
        {
            var granted = context.User.GetPermissions(_options.PermissionClaimType);
            if (Satisfies(granted, requirement, wildcards))
            {
                context.Succeed(requirement);
                return;
            }
            if (claimsAreFromStore) return;
        }

        var evaluated = await _evaluator.EvaluateAsync(context.User, http?.RequestAborted ?? default);
        if (Satisfies(evaluated, requirement, wildcards)) context.Succeed(requirement);
    }

    private static bool Satisfies(IReadOnlyCollection<Permission> granted, PermissionRequirement requirement, ScopeWildcardOptions wildcards) =>
        requirement.AnyOf.Any(required => granted.Any(g => PermissionWildcards.Covers(g, required, wildcards)));
}

/// <summary>Builds the policy behind <see cref="HasPermissionAttribute"/> on demand; defers every other policy name.</summary>
public sealed class PermissionPolicyProvider : IAuthorizationPolicyProvider
{
    private readonly IAuthorizationPolicyProvider _fallback;
    private readonly ConcurrentDictionary<string, AuthorizationPolicy> _policies = new();

    // inner: the host's own provider, if it had one; every policy name that is not perm:... goes to it.
    public PermissionPolicyProvider(IOptions<AuthorizationOptions> options, IAuthorizationPolicyProvider? inner = null) =>
        _fallback = inner ?? new DefaultAuthorizationPolicyProvider(options);

    public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (!policyName.StartsWith(HasPermissionAttribute.PolicyPrefix, System.StringComparison.Ordinal))
            return _fallback.GetPolicyAsync(policyName);

        if (_policies.TryGetValue(policyName, out var cached)) return Task.FromResult<AuthorizationPolicy?>(cached);

        var values = policyName.Substring(HasPermissionAttribute.PolicyPrefix.Length)
            .Split(HasPermissionAttribute.Separator, System.StringSplitOptions.RemoveEmptyEntries);
        var permissions = new List<Permission>();
        foreach (var value in values)
        {
            if (!Permission.TryParse(value, out var permission)) return _fallback.GetPolicyAsync(policyName);
            permissions.Add(permission);
        }
        if (permissions.Count == 0) return _fallback.GetPolicyAsync(policyName);

        var policy = new AuthorizationPolicyBuilder().AddRequirements(new PermissionRequirement(permissions)).Build();
        return Task.FromResult<AuthorizationPolicy?>(_policies.GetOrAdd(policyName, policy));
    }

    public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => _fallback.GetDefaultPolicyAsync();

    public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => _fallback.GetFallbackPolicyAsync();
}
