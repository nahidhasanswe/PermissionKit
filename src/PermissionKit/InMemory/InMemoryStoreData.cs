using System;
using System.Collections.Generic;
using System.Linq;
using PermissionKit.Abstractions;

namespace PermissionKit.InMemory;

/// <summary>
/// The state shared by the in-memory stores, behind one lock. Sharing it is what lets them behave like the EF stores:
/// removing a permission from a resource (or deleting the resource) also removes every grant of it, and granting a
/// permission that no resource declares is rejected.
/// </summary>
public sealed class InMemoryStoreData
{
    internal object Gate { get; } = new();
    internal Dictionary<string, PermissionResource> Resources { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, HashSet<Permission>> Roles { get; } = new(StringComparer.Ordinal);
    internal Dictionary<object, HashSet<Permission>> Users { get; } = new();
    internal HashSet<Permission> Defaults { get; set; } = new();

    /// <summary>Caller holds <see cref="Gate"/>.</summary>
    internal HashSet<Permission> DeclaredPermissions() => new(Resources.Values.SelectMany(r => r.Permissions));

    /// <summary>Caller holds <see cref="Gate"/>. Throws if any permission is not declared by a resource.</summary>
    internal void EnsureDeclared(IEnumerable<Permission> permissions)
    {
        var declared = DeclaredPermissions();
        var unknown = permissions.Where(p => !declared.Contains(p)).Distinct().ToList();
        if (unknown.Count > 0)
            throw new InvalidOperationException(
                $"Unknown permissions: {string.Join(", ", unknown)}. Create their resource first (the managers validate this for you).");
    }

    /// <summary>Caller holds <see cref="Gate"/>. Drops every grant of a permission that no resource declares any more.</summary>
    internal void PruneGrants()
    {
        var declared = DeclaredPermissions();
        foreach (var set in Roles.Values.Concat(Users.Values)) set.RemoveWhere(p => !declared.Contains(p));
        foreach (var empty in Roles.Where(r => r.Value.Count == 0).Select(r => r.Key).ToList()) Roles.Remove(empty);
        foreach (var empty in Users.Where(u => u.Value.Count == 0).Select(u => u.Key).ToList()) Users.Remove(empty);
        Defaults.RemoveWhere(p => !declared.Contains(p));
    }
}
