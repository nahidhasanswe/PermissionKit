using System;
using System.Collections.Generic;
using System.Linq;

namespace PermissionKit.Abstractions;

/// <summary>Wildcard matching rules, see <see cref="ScopeWildcardOptions"/>. Everything is exact when wildcards are disabled.</summary>
public static class PermissionWildcards
{
    /// <summary>True if holding <paramref name="granted"/> satisfies a requirement for <paramref name="required"/>.</summary>
    public static bool Covers(Permission granted, Permission required, ScopeWildcardOptions options)
    {
        if (granted.Equals(required)) return true;
        if (!options.Enabled) return false;
        if (!Same(granted.Resource, required.Resource)) return false;

        var anyAction = IsWildcard(granted.Action, options.ActionWildcard);
        if (!anyAction && !Same(granted.Action, required.Action)) return false;

        if (granted.Scope is null) return anyAction || required.Scope is null;
        if (IsWildcard(granted.Scope, options.ScopeWildcard)) return required.Scope is not null;
        return Same(granted.Scope, required.Scope);
    }

    /// <summary>True if the permission uses a wildcard action or scope (only meaningful when enabled).</summary>
    public static bool IsWildcardGrant(Permission permission, ScopeWildcardOptions options) =>
        options.Enabled
        && (IsWildcard(permission.Action, options.ActionWildcard)
            || (permission.Scope is not null && IsWildcard(permission.Scope, options.ScopeWildcard)));

    /// <summary>
    /// The granted permissions plus every permission they cover. <paramref name="permissionsOf"/> returns the declared
    /// permissions of a resource, or null if it is unknown.
    /// </summary>
    public static HashSet<Permission> Expand(
        IEnumerable<Permission> granted,
        Func<string, IReadOnlyCollection<Permission>?> permissionsOf,
        ScopeWildcardOptions options)
    {
        var result = new HashSet<Permission>(granted);
        if (!options.Enabled) return result;

        foreach (var grant in result.Where(g => IsWildcardGrant(g, options)).ToList())
        {
            var candidates = permissionsOf(grant.Resource);
            if (candidates is null) continue;
            foreach (var candidate in candidates.Where(c => Covers(grant, c, options)))
                result.Add(candidate);
        }
        return result;
    }

    private static bool IsWildcard(string value, string? wildcard) =>
        !string.IsNullOrEmpty(wildcard) && Same(value, wildcard);

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
