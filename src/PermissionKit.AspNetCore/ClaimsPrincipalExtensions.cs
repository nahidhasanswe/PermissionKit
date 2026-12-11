using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using PermissionKit.Abstractions;

namespace PermissionKit.AspNetCore;

/// <summary>
/// Read permission claims off a principal. Pass <c>claimType</c> when the host changed
/// <see cref="PermissionKitOptions.PermissionClaimType"/>.
/// </summary>
public static class PermissionClaimsPrincipalExtensions
{
    public static IReadOnlyCollection<Permission> GetPermissions(
        this ClaimsPrincipal principal, string claimType = PermissionKitOptions.DefaultPermissionClaimType)
    {
        var result = new HashSet<Permission>();
        foreach (var claim in principal.FindAll(claimType))
            if (Permission.TryParse(claim.Value, out var permission)) result.Add(permission);
        return result;
    }

    /// <summary>Pass <c>options.ScopeWildcards</c> as <c>wildcards</c> to let wildcard claims such as <c>order:all</c> match.</summary>
    public static bool HasPermission(
        this ClaimsPrincipal principal, Permission permission,
        string claimType = PermissionKitOptions.DefaultPermissionClaimType, ScopeWildcardOptions? wildcards = null)
    {
        var granted = principal.GetPermissions(claimType);
        return wildcards is null
            ? granted.Contains(permission)
            : granted.Any(g => PermissionWildcards.Covers(g, permission, wildcards));
    }

    public static bool HasPermission(
        this ClaimsPrincipal principal, string permission,
        string claimType = PermissionKitOptions.DefaultPermissionClaimType, ScopeWildcardOptions? wildcards = null) =>
        Permission.TryParse(permission, out var parsed) && principal.HasPermission(parsed, claimType, wildcards);

    /// <summary>True if the principal has at least one of the permissions. Unparseable strings are ignored.</summary>
    public static bool HasAnyPermission(
        this ClaimsPrincipal principal, IEnumerable<string> permissions, string claimType, ScopeWildcardOptions? wildcards = null) =>
        permissions.Any(p => principal.HasPermission(p, claimType, wildcards));

    public static bool HasAnyPermission(this ClaimsPrincipal principal, params string[] permissions) =>
        principal.HasAnyPermission(permissions, PermissionKitOptions.DefaultPermissionClaimType);
}
