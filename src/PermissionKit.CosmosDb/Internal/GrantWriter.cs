using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit.CosmosDb;

/// <summary>Reads and replaces the permission set of one grant item (role, user or default) with ETag optimistic concurrency.</summary>
internal static class GrantWriter
{
    private const int Attempts = 8;

    public static string Key(Permission p) => p.ToString().ToLowerInvariant();

    public static IReadOnlyCollection<Permission> ToPermissions(IEnumerable<string> keys) =>
        keys.Select(k => Permission.TryParse(k, out var p) ? p : null).OfType<Permission>().ToList();

    public static async Task<IReadOnlyCollection<Permission>> GetAsync(PermissionKitCosmosContext db, string pk, CancellationToken ct)
    {
        var doc = await db.ReadAsync<GrantDoc>(PermissionKitCosmosContext.GrantId, pk, ct).ConfigureAwait(false);
        return doc is null ? Array.Empty<Permission>() : ToPermissions(doc.Keys);
    }

    public static async Task SetAsync(
        PermissionKitCosmosContext db, string pk, string type, string? key, IReadOnlyCollection<Permission> permissions, CancellationToken ct)
    {
        var keys = permissions.Select(Key).Distinct().ToList();
        if (keys.Count > db.Options.MaxPermissionsPerDocument)
            throw new PermissionValidationException(
                $"At most {db.Options.MaxPermissionsPerDocument} permissions can be granted to one role, user or the default set.", permissions);
        await EnsureDeclaredAsync(db, keys, permissions, ct).ConfigureAwait(false);

        const string id = PermissionKitCosmosContext.GrantId;
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var current = await db.ReadAsync<GrantDoc>(id, pk, ct).ConfigureAwait(false);
            if (keys.Count == 0)
            {
                if (current is null || await db.DeleteAsync(id, pk, current.ETag, ct).ConfigureAwait(false)) return;
                continue;
            }
            if (current is null)
            {
                var doc = new GrantDoc { Id = id, Pk = pk, Type = type, Key = key, Keys = keys };
                if (await db.CreateAsync(doc, pk, ct).ConfigureAwait(false)) return;
                continue; // another writer created it first: re-read
            }
            if (current.Keys.Count == keys.Count && !current.Keys.Except(keys).Any()) return; // nothing changed
            current.Keys = keys;
            if (await db.ReplaceAsync(current, id, pk, current.ETag, ct).ConfigureAwait(false)) return;
        }
        throw new InvalidOperationException("The permissions kept changing while they were being updated; try again.");
    }

    private static async Task EnsureDeclaredAsync(
        PermissionKitCosmosContext db, List<string> keys, IReadOnlyCollection<Permission> permissions, CancellationToken ct)
    {
        if (keys.Count == 0) return;
        var known = new HashSet<string>();
        foreach (var doc in await db.FindResourcesByKeysAsync(keys, ct).ConfigureAwait(false)) known.UnionWith(doc.Keys);
        var unknown = permissions.Where(p => !known.Contains(Key(p))).Distinct().ToList();
        if (unknown.Count > 0)
            throw new InvalidOperationException(
                $"Unknown permissions: {string.Join(", ", unknown)}. Create their resource first (the managers validate this for you).");
    }
}
