using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using PermissionKit.Abstractions;

namespace PermissionKit.AspNetCore;

internal static class PermissionClaims
{
    /// <summary>Removes every permission claim the caller arrived with, from all identities.</summary>
    public static void RemoveAll(ClaimsPrincipal principal, string claimType)
    {
        foreach (var identity in principal.Identities)
            foreach (var claim in identity.FindAll(claimType).ToList())
                identity.RemoveClaim(claim);
    }

    /// <summary>Adds a claim for each permission the principal does not already carry. Safe to call repeatedly.</summary>
    public static void AddMissing(ClaimsPrincipal principal, IEnumerable<Permission> permissions, string claimType)
    {
        var existing = new HashSet<string>(principal.FindAll(claimType).Select(c => c.Value), StringComparer.OrdinalIgnoreCase);
        var missing = permissions.Select(p => p.ToString()).Where(existing.Add).ToList();
        if (missing.Count == 0) return;

        var identity = principal.Identities.FirstOrDefault(i => i.IsAuthenticated);
        if (identity is null)
        {
            identity = new ClaimsIdentity();
            principal.AddIdentity(identity);
        }
        identity.AddClaims(missing.Select(v => new Claim(claimType, v)));
    }
}
