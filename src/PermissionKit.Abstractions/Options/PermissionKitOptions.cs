using System;
using System.Security.Claims;

namespace PermissionKit.Abstractions;

public sealed class PermissionKitOptions
{
    public const string DefaultPermissionClaimType = "permission";

    /// <summary>Claim type used for permission claims. Default <c>permission</c>.</summary>
    public string PermissionClaimType { get; set; } = DefaultPermissionClaimType;

    /// <summary>Primary claim holding the user key. Default <c>sub</c>.</summary>
    public string UserIdClaimType { get; set; } = "sub";

    /// <summary>Used when <see cref="UserIdClaimType"/> is absent. Default <see cref="ClaimTypes.NameIdentifier"/>.</summary>
    public string UserIdFallbackClaimType { get; set; } = ClaimTypes.NameIdentifier;

    /// <summary>Claim type holding role keys. Default <see cref="ClaimTypes.Role"/>.</summary>
    public string RoleClaimType { get; set; } = ClaimTypes.Role;

    /// <summary>How long evaluated policies stay cached. Default 10 minutes.</summary>
    public TimeSpan CacheDuration { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Whether permission claims that arrive with the caller (for example inside a JWT) are believed. Default false:
    /// the middleware replaces them with the permissions from the stores, so revoking a permission takes effect
    /// immediately instead of when the token expires. Set it to true only if you issue the permission claims yourself.
    /// </summary>
    public bool TrustTokenPermissionClaims { get; set; }

    /// <summary>Optional wildcard permissions such as <c>order:all</c>. Disabled by default.</summary>
    public ScopeWildcardOptions ScopeWildcards { get; } = new();
}
