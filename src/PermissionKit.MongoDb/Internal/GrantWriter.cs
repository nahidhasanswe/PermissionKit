using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Driver;
using PermissionKit.Abstractions;
using PermissionKit.MongoDb.Documents;

namespace PermissionKit.MongoDb;

/// <summary>Reads and replaces the permission set of one grant document (role, user or default) with optimistic concurrency.</summary>
internal static class GrantWriter
{
    private const int Attempts = 5;

    public static string Key(Permission p) => p.ToString().ToLowerInvariant();

    public static IReadOnlyCollection<Permission> ToPermissions(IEnumerable<string> keys) =>
        keys.Select(k => Permission.TryParse(k, out var p) ? p : null).OfType<Permission>().ToList();

    public static async Task<IReadOnlyCollection<Permission>> GetAsync<TId>(
        IMongoCollection<GrantDoc<TId>> collection, IClientSessionHandle? session, TId id, CancellationToken ct)
    {
        var doc = await collection.OneAsync(session, Builders<GrantDoc<TId>>.Filter.Eq(d => d.Id, id), ct).ConfigureAwait(false);
        return doc is null ? Array.Empty<Permission>() : ToPermissions(doc.Keys);
    }

    public static async Task SetAsync<TId>(
        MongoCollections db, IMongoCollection<GrantDoc<TId>> collection, IClientSessionHandle? session,
        TId id, IReadOnlyCollection<Permission> permissions, CancellationToken ct)
    {
        var keys = permissions.Select(Key).Distinct().ToList();
        if (keys.Count > db.Options.MaxPermissionsPerDocument)
            throw new PermissionValidationException(
                $"At most {db.Options.MaxPermissionsPerDocument} permissions can be granted to one role, user or the default set.", permissions);
        await EnsureDeclaredAsync(db, session, keys, permissions, ct).ConfigureAwait(false);

        var idFilter = Builders<GrantDoc<TId>>.Filter.Eq(d => d.Id, id);
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var current = await collection.OneAsync(session, idFilter, ct).ConfigureAwait(false);
            if (keys.Count == 0)
            {
                if (current is not null) await collection.DeleteAsync(session, idFilter, ct).ConfigureAwait(false);
                return;
            }
            if (current is null)
            {
                try
                {
                    await collection.InsertAsync(session, new GrantDoc<TId> { Id = id, Keys = keys, Version = 1 }, ct).ConfigureAwait(false);
                    return;
                }
                catch (Exception e) when (Ops.IsDuplicateKey(e)) { continue; } // another writer created it first: re-read
            }
            else
            {
                if (current.Keys.Count == keys.Count && !current.Keys.Except(keys).Any()) return; // nothing changed
                var matched = await collection.ReplaceAsync(session,
                    idFilter & Builders<GrantDoc<TId>>.Filter.Eq(d => d.Version, current.Version),
                    new GrantDoc<TId> { Id = id, Keys = keys, Version = current.Version + 1 }, ct).ConfigureAwait(false);
                if (matched == 1) return;
            }
        }
        throw new InvalidOperationException("The permissions kept changing while they were being updated; try again.");
    }

    private static async Task EnsureDeclaredAsync(
        MongoCollections db, IClientSessionHandle? session, List<string> keys, IReadOnlyCollection<Permission> permissions, CancellationToken ct)
    {
        if (keys.Count == 0) return;
        var known = new HashSet<string>();
        foreach (var chunk in keys.Chunk(1000))
        {
            var docs = await db.Resources.ListAsync(session, Builders<ResourceDoc>.Filter.AnyIn(r => r.Keys, chunk), ct).ConfigureAwait(false);
            foreach (var doc in docs) known.UnionWith(doc.Keys);
        }
        var unknown = permissions.Where(p => !known.Contains(Key(p))).Distinct().ToList();
        if (unknown.Count > 0)
            throw new InvalidOperationException(
                $"Unknown permissions: {string.Join(", ", unknown)}. Create their resource first (the managers validate this for you).");
    }
}
