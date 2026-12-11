using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;

namespace PermissionKit;

/// <summary>
/// Effective permissions = default ∪ user ∪ roles. Roles come from <see cref="IUserRoleResolver{TUserKey}"/> when one is
/// registered; otherwise, for principals, from the role claims. Anonymous callers get the default permissions only.
/// </summary>
public sealed class DefaultPolicyEvaluator<TUserKey> : IPolicyEvaluator<TUserKey> where TUserKey : notnull
{
    private readonly IDefaultPermissionStore _defaults;
    private readonly IUserPermissionStore<TUserKey> _users;
    private readonly IRolePermissionStore _roles;
    private readonly IResourceStore _resources;
    private readonly IPolicyCache<TUserKey> _cache;
    private readonly IUserKeyAccessor<TUserKey> _keys;
    private readonly PermissionKitOptions _options;
    private readonly IUserRoleResolver<TUserKey>? _roleResolver;

    public DefaultPolicyEvaluator(
        IDefaultPermissionStore defaults,
        IUserPermissionStore<TUserKey> users,
        IRolePermissionStore roles,
        IResourceStore resources,
        IPolicyCache<TUserKey> cache,
        IUserKeyAccessor<TUserKey> keys,
        IOptions<PermissionKitOptions> options,
        IUserRoleResolver<TUserKey>? roleResolver = null)
    {
        _defaults = defaults;
        _users = users;
        _roles = roles;
        _resources = resources;
        _cache = cache;
        _keys = keys;
        _options = options.Value;
        _roleResolver = roleResolver;
    }

    public Task<PolicyResult<TUserKey>> EvaluateAsync(TUserKey userId, CancellationToken ct = default) =>
        EvaluateCoreAsync(userId, null, ct);

    public async Task<PolicyResult<TUserKey>> EvaluateAsync(ClaimsPrincipal principal, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(principal);

        if (_keys.TryGetUserKey(principal, out var userId))
            return await EvaluateCoreAsync(userId, principal, ct).ConfigureAwait(false);

        var defaults = await _defaults.GetPermissionsAsync(ct).ConfigureAwait(false);
        var anonymous = await ExpandAsync(new HashSet<Permission>(defaults), ct).ConfigureAwait(false);
        return new PolicyResult<TUserKey>(default, Array.Empty<string>(), anonymous.ToList(), isAnonymous: true);
    }

    private async Task<PolicyResult<TUserKey>> EvaluateCoreAsync(TUserKey userId, ClaimsPrincipal? principal, CancellationToken ct)
    {
        // Capture the cache version first: if a grant is revoked while this evaluation is loading, the result is
        // written under the old version and is never served.
        // Without a role resolver and without a principal the roles are unknown, so the result would be incomplete:
        // neither serve nor store it through the cache, which holds policies built from a caller's role claims.
        var useCache = _roleResolver is not null || principal is not null;
        var version = useCache ? await _cache.GetVersionAsync(userId, ct).ConfigureAwait(false) : string.Empty;
        var cached = useCache ? await _cache.GetAsync(userId, version, ct).ConfigureAwait(false) : null;
        // Roles taken from claims can change without any store write (a new token), so a cached policy only counts
        // while the caller's role claims still match the roles it was built from.
        if (cached is not null && (_roleResolver is not null || principal is null || SameRoles(cached.Roles, ClaimRoles(principal))))
            return cached;

        IReadOnlyCollection<string> roleKeys;
        if (_roleResolver is not null)
            roleKeys = await _roleResolver.GetRolesAsync(userId, ct).ConfigureAwait(false);
        else if (principal is not null)
            roleKeys = ClaimRoles(principal);
        else
            roleKeys = Array.Empty<string>();
        roleKeys = roleKeys.Distinct(StringComparer.Ordinal).ToList();

        // Sequential on purpose: EF-backed stores share one DbContext, which is not thread-safe.
        var permissions = new HashSet<Permission>(await _defaults.GetPermissionsAsync(ct).ConfigureAwait(false));
        permissions.UnionWith(await _users.GetPermissionsAsync(userId, ct).ConfigureAwait(false));
        if (roleKeys.Count > 0)
        {
            foreach (var role in await _roles.GetPermissionsAsync(roleKeys, ct).ConfigureAwait(false))
                permissions.UnionWith(role.Permissions);
        }

        permissions = await ExpandAsync(permissions, ct).ConfigureAwait(false);
        var result = new PolicyResult<TUserKey>(userId, roleKeys, permissions.ToList());
        if (useCache) await _cache.SetAsync(userId, result, version, ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>With wildcards enabled, adds every declared permission that a wildcard grant covers.</summary>
    private async Task<HashSet<Permission>> ExpandAsync(HashSet<Permission> granted, CancellationToken ct)
    {
        var wildcards = _options.ScopeWildcards;
        if (!wildcards.Enabled) return granted;

        var declared = new Dictionary<string, IReadOnlyCollection<Permission>>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in granted.Where(g => PermissionWildcards.IsWildcardGrant(g, wildcards))
                     .Select(g => g.Resource).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var resource = await _resources.FindByNameAsync(name, ct).ConfigureAwait(false);
            if (resource is not null) declared[name] = resource.Permissions;
        }
        return PermissionWildcards.Expand(granted, name => declared.TryGetValue(name, out var list) ? list : null, wildcards);
    }

    private IReadOnlyCollection<string> ClaimRoles(ClaimsPrincipal principal) =>
        principal.Identities.Where(i => i.IsAuthenticated)
            .SelectMany(i => i.FindAll(_options.RoleClaimType)).Select(c => c.Value).Distinct(StringComparer.Ordinal).ToList();

    private static bool SameRoles(IReadOnlyCollection<string> cached, IReadOnlyCollection<string> current) =>
        new HashSet<string>(cached, StringComparer.Ordinal).SetEquals(current);
}
