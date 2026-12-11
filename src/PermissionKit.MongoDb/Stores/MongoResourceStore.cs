using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Driver;
using PermissionKit.Abstractions;
using PermissionKit.MongoDb.Documents;

namespace PermissionKit.MongoDb;

/// <summary>
/// Resources and their declared permissions. Removing a permission (by update or delete) first removes it from every
/// grant, then changes the resource, so a crash in between can leave a permission that is still declared but never a
/// grant of one that is not. Both steps are idempotent, and they share one transaction when the server supports it.
/// </summary>
public sealed class MongoResourceStore : IResourceStore
{
    private const int Attempts = 5;
    private readonly MongoCollections _db;
    private readonly MongoSessionAccessor _session;

    public MongoResourceStore(MongoCollections db, MongoSessionAccessor session)
    {
        _db = db;
        _session = session;
    }

    private IClientSessionHandle? Session => _session.Session;
    private static string Normalize(string name) => name.ToLowerInvariant();

    private static PermissionResource ToResource(ResourceDoc d) => new(d.Name, GrantWriter.ToPermissions(d.Permissions).ToList());

    private ResourceDoc ToDoc(PermissionResource resource, long version)
    {
        var distinct = new HashSet<Permission>(resource.Permissions).ToList();
        if (distinct.Count > _db.Options.MaxPermissionsPerDocument)
            throw new PermissionValidationException(
                $"A resource can declare at most {_db.Options.MaxPermissionsPerDocument} permissions.", distinct);
        return new ResourceDoc
        {
            Id = Normalize(resource.Name),
            Name = resource.Name,
            Permissions = distinct.Select(p => p.ToString()).ToList(),
            Keys = distinct.Select(GrantWriter.Key).ToList(),
            Version = version,
        };
    }

    public async Task<PermissionResource?> FindByNameAsync(string name, CancellationToken ct = default)
    {
        var doc = await _db.Resources.OneAsync(Session, Builders<ResourceDoc>.Filter.Eq(r => r.Id, Normalize(name)), ct).ConfigureAwait(false);
        return doc is null ? null : ToResource(doc);
    }

    public async Task<IReadOnlyList<PermissionResource>> ListAsync(string? search, int offset, int limit, CancellationToken ct = default)
    {
        var filter = string.IsNullOrWhiteSpace(search)
            ? Builders<ResourceDoc>.Filter.Empty
            : Builders<ResourceDoc>.Filter.Regex(r => r.Id, new BsonRegularExpression(Regex.Escape(Normalize(search))));
        var docs = await _db.Resources.ListAsync(Session, filter, ct,
            sort: Builders<ResourceDoc>.Sort.Ascending(r => r.Id), skip: offset, limit: limit).ConfigureAwait(false);
        return docs.Select(ToResource).ToList();
    }

    public async Task CreateAsync(PermissionResource resource, CancellationToken ct = default)
    {
        try
        {
            await _db.Resources.InsertAsync(Session, ToDoc(resource, 1), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (Ops.IsDuplicateKey(e))
        {
            throw new InvalidOperationException($"Resource '{resource.Name}' already exists.");
        }
    }

    public async Task UpdateAsync(PermissionResource resource, CancellationToken ct = default)
    {
        var idFilter = Builders<ResourceDoc>.Filter.Eq(r => r.Id, Normalize(resource.Name));
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var current = await _db.Resources.OneAsync(Session, idFilter, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Resource '{resource.Name}' does not exist.");
            var next = ToDoc(resource, current.Version + 1);
            if (current.Name == next.Name && current.Permissions.Count == next.Permissions.Count
                && !current.Permissions.Except(next.Permissions).Any())
                return; // nothing changed (same casing, same set)

            await _db.RemoveGrantsAsync(Session, current.Keys.Except(next.Keys).ToList(), ct).ConfigureAwait(false);
            var matched = await _db.Resources.ReplaceAsync(Session,
                idFilter & Builders<ResourceDoc>.Filter.Eq(r => r.Version, current.Version), next, ct).ConfigureAwait(false);
            if (matched == 1) return;
        }
        throw new InvalidOperationException($"Resource '{resource.Name}' kept changing while it was being updated; try again.");
    }

    public async Task DeleteAsync(string name, CancellationToken ct = default)
    {
        var idFilter = Builders<ResourceDoc>.Filter.Eq(r => r.Id, Normalize(name));
        var current = await _db.Resources.OneAsync(Session, idFilter, ct).ConfigureAwait(false);
        if (current is null) return;
        await _db.RemoveGrantsAsync(Session, current.Keys, ct).ConfigureAwait(false);
        await _db.Resources.DeleteAsync(Session, idFilter, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyCollection<Permission>> FindPermissionsAsync(IEnumerable<Permission> permissions, CancellationToken ct = default)
    {
        var wanted = new HashSet<string>(permissions.Select(GrantWriter.Key));
        var found = new Dictionary<string, Permission>();
        foreach (var chunk in wanted.Chunk(1000))
        {
            var docs = await _db.Resources.ListAsync(Session, Builders<ResourceDoc>.Filter.AnyIn(r => r.Keys, chunk), ct).ConfigureAwait(false);
            foreach (var doc in docs)
                foreach (var declared in GrantWriter.ToPermissions(doc.Permissions))
                    if (wanted.Contains(GrantWriter.Key(declared))) found[GrantWriter.Key(declared)] = declared;
        }
        return found.Values.ToList();
    }
}
