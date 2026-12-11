using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PermissionKit.Abstractions;

namespace PermissionKit.EntityFrameworkCore;

internal static class PkKeys
{
    public const int InClauseChunk = 500;

    public static string Normalize(string value) => value.ToLowerInvariant();

    public static string Of(Permission permission) => permission.ToString().ToLowerInvariant();

    public static Permission ToPermission(string resource, string action, string scope) =>
        new(resource, action, scope.Length == 0 ? null : scope);

    public static PermissionResource ToResource(PkResource resource) =>
        new(resource.Name, resource.Permissions
            .OrderBy(p => p.Action, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Scope, StringComparer.OrdinalIgnoreCase)
            .Select(p => ToPermission(resource.Name, p.Action, p.Scope)).ToList());

    public static PkResourcePermission NewResourcePermission(Permission permission) => new()
    {
        Id = Guid.NewGuid(),
        Action = permission.Action,
        Scope = permission.Scope ?? string.Empty,
        NormalizedKey = Of(permission),
    };
}

/// <summary>Shared "make this set of grants equal that set of permissions" logic for the role, user and default stores.</summary>
internal static class GrantSync
{
    public static async Task<Dictionary<string, Guid>> ResolveIdsAsync(
        DbContext db, IEnumerable<Permission> permissions, CancellationToken ct)
    {
        var keys = permissions.Select(PkKeys.Of).Distinct().ToList();
        var map = new Dictionary<string, Guid>();
        foreach (var chunk in keys.Chunk(PkKeys.InClauseChunk))
        {
            var part = chunk.ToList();
            var rows = await db.Set<PkResourcePermission>().AsNoTracking()
                .Where(p => part.Contains(p.NormalizedKey))
                .Select(p => new { p.NormalizedKey, p.Id })
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var row in rows) map[row.NormalizedKey] = row.Id;
        }

        var missing = keys.Where(k => !map.ContainsKey(k)).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException(
                $"Unknown permissions: {string.Join(", ", missing)}. Create their resource first (the managers validate this for you).");
        return map;
    }

    public static async Task ApplyAsync<TGrant>(
        DbContext db,
        IReadOnlyList<TGrant> current,
        Func<TGrant, string> normalizedKeyOf,
        Func<Guid, TGrant> create,
        IEnumerable<Permission> desired,
        CancellationToken ct) where TGrant : class
    {
        // Normalized keys are valid lower-cased permission strings, so they parse back losslessly for diffing.
        var diff = PermissionDiff.Compute(current.Select(g => Permission.Parse(normalizedKeyOf(g))), desired);
        if (diff.IsEmpty) return;

        var removeKeys = diff.ToRemove.Select(PkKeys.Of).ToHashSet();
        db.RemoveRange(current.Where(g => removeKeys.Contains(normalizedKeyOf(g))));

        if (diff.ToAdd.Count > 0)
        {
            var ids = await ResolveIdsAsync(db, diff.ToAdd, ct).ConfigureAwait(false);
            foreach (var permission in diff.ToAdd) db.Add(create(ids[PkKeys.Of(permission)]));
        }

        await PkTracking.SaveAsync(db, ct).ConfigureAwait(false);
    }
}
