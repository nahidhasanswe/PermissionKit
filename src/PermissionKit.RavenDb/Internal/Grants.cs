using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;
using PermissionKit.RavenDb.Documents;
using Raven.Client.Documents;
using Raven.Client.Documents.Linq;

namespace PermissionKit.RavenDb;

/// <summary>Reads and replaces the permission set of one grant document (role, user or default), and the cascade over all of them.</summary>
internal static class Grants
{
    public static string Key(Permission p) => p.ToString().ToLowerInvariant();

    public static IReadOnlyCollection<Permission> ToPermissions(IEnumerable<string> keys) =>
        keys.Select(k => Permission.TryParse(k, out var p) ? p : null).OfType<Permission>().ToList();

    public static async Task<IReadOnlyCollection<Permission>> GetAsync(RavenSessionAccessor accessor, string id)
    {
        var doc = await accessor.ReadAsync(w => w.Session.LoadAsync<PkGrant>(id)).ConfigureAwait(false);
        return doc is null ? Array.Empty<Permission>() : ToPermissions(doc.Keys);
    }

    public static Task SetAsync(
        RavenSessionAccessor accessor, string id, string key, IReadOnlyCollection<Permission> permissions, CancellationToken ct)
    {
        var keys = permissions.Select(Key).Distinct().ToList();
        if (keys.Count > accessor.Options.MaxPermissionsPerDocument)
            throw new PermissionValidationException(
                $"At most {accessor.Options.MaxPermissionsPerDocument} permissions can be granted to one role, user or the default set.", permissions);
        return accessor.WriteAsync(async w =>
        {
            await EnsureDeclaredAsync(w, keys, permissions).ConfigureAwait(false);
            var session = w.Session;
            var current = await session.LoadAsync<PkGrant>(id, ct).ConfigureAwait(false);
            w.TouchedGrantIds.Add(id);
            if (keys.Count == 0)
            {
                if (current is not null) session.Delete(current);
                return;
            }
            if (current is null)
            {
                await session.StoreAsync(new PkGrant { Id = id, Key = key, Keys = keys }, id, ct).ConfigureAwait(false);
                return;
            }
            if (current.Keys.Count == keys.Count && !current.Keys.Except(keys).Any()) return; // nothing changed
            current.Keys = keys;
        }, ct);
    }

    /// <summary>Permissions belong to the resource named by their first part, so the declaring documents are loaded by id (no index, sees pending changes).</summary>
    public static async Task<Dictionary<string, PkResource>> LoadResourcesAsync(RavenWork w, IEnumerable<Permission> permissions)
    {
        var ids = permissions.Select(p => Ids.Resource(p.Resource)).Distinct().ToList();
        var loaded = new Dictionary<string, PkResource>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in ids.Chunk(1000))
            foreach (var (id, doc) in await w.Session.LoadAsync<PkResource>(chunk).ConfigureAwait(false))
                if (doc is not null) loaded[id] = doc;
        return loaded;
    }

    private static async Task EnsureDeclaredAsync(RavenWork w, List<string> keys, IReadOnlyCollection<Permission> permissions)
    {
        if (keys.Count == 0) return;
        var resources = await LoadResourcesAsync(w, permissions).ConfigureAwait(false);
        var unknown = permissions
            .Where(p => !resources.TryGetValue(Ids.Resource(p.Resource), out var r) || !r.Permissions.Any(d => string.Equals(d, p.ToString(), StringComparison.OrdinalIgnoreCase)))
            .Distinct().ToList();
        if (unknown.Count > 0)
            throw new InvalidOperationException(
                $"Unknown permissions: {string.Join(", ", unknown)}. Create their resource first (the managers validate this for you).");

        // The grant is only valid while those resources are unchanged. They are merely read, so RavenDB would not check them:
        // add a no-op patch carrying their change vector, which makes the save fail (and the work repeat) if a resource was
        // changed or deleted meanwhile. A no-op patch writes nothing, so grants on the same resource do not conflict with each other.
        foreach (var id in resources.Keys) w.GuardedIds.Add(id); // the patches are queued just before the save (see RavenWork.FlushGuardsAsync)
    }

    /// <summary>
    /// Removes the given (lower-cased) permission keys from every role, user and the default grant, deleting documents that end up
    /// empty. Candidates come from the <c>PkGrants/ByKeys</c> index with <c>WaitForNonStaleResults</c> (a grant saved a moment ago
    /// must be found), plus the grant documents this session touched (not yet saved, so invisible to the index).
    /// </summary>
    public static async Task RemoveAsync(RavenWork w, IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        if (keys.Count == 0) return;
        var session = w.Session;
        var remove = new HashSet<string>(keys);
        var candidates = new Dictionary<string, PkGrant>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in keys.Chunk(512))
        {
            var found = await session.Query<PkGrant, PkGrants_ByKeys>()
                .Customize(x => x.WaitForNonStaleResults())
                .Where(g => g.Keys.ContainsAny(chunk))
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var doc in found) candidates[doc.Id] = doc;
        }
        foreach (var id in w.TouchedGrantIds)
        {
            var doc = await session.LoadAsync<PkGrant>(id, ct).ConfigureAwait(false);
            if (doc is not null) candidates[id] = doc;
        }
        foreach (var doc in candidates.Values)
        {
            if (await session.LoadAsync<PkGrant>(doc.Id, ct).ConfigureAwait(false) is null) continue; // deleted earlier in this session
            if (!doc.Keys.Any(remove.Contains)) continue;
            var left = doc.Keys.Where(k => !remove.Contains(k)).ToList();
            if (left.Count == 0) session.Delete(doc);
            else doc.Keys = left;
        }
    }
}
