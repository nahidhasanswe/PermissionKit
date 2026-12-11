using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Azure.Cosmos;
using PermissionKit.Abstractions;
using Permission = PermissionKit.Abstractions.Permission;

namespace PermissionKit.CosmosDb;

/// <summary>
/// Resources and their declared permissions, all in one logical partition (<c>res</c>), so listing and permission lookups
/// are single-partition queries. Removing a permission (by update or delete) first removes it from every grant, then changes
/// the resource, so a crash in between can leave a permission that is still declared but never a grant of one that is not.
/// Both steps are idempotent; Cosmos cannot make them atomic because grants live in other partitions.
/// </summary>
public sealed class CosmosResourceStore : IResourceStore
{
    private const int Attempts = 8;
    private readonly PermissionKitCosmosContext _db;

    public CosmosResourceStore(PermissionKitCosmosContext db) => _db = db;

    private static PermissionResource ToResource(ResourceDoc d) => new(d.Name, GrantWriter.ToPermissions(d.Permissions).ToList());

    private ResourceDoc ToDoc(PermissionResource resource)
    {
        var distinct = new HashSet<Permission>(resource.Permissions).ToList();
        if (distinct.Count > _db.Options.MaxPermissionsPerDocument)
            throw new PermissionValidationException(
                $"A resource can declare at most {_db.Options.MaxPermissionsPerDocument} permissions.", distinct);
        return new ResourceDoc
        {
            Id = PermissionKitCosmosContext.ResourceId(resource.Name),
            Pk = PermissionKitCosmosContext.ResourcePk,
            Name = resource.Name,
            NameKey = resource.Name.ToLowerInvariant(),
            Permissions = distinct.Select(p => p.ToString()).ToList(),
            Keys = distinct.Select(GrantWriter.Key).ToList(),
        };
    }

    private Task<ResourceDoc?> ReadAsync(string name, CancellationToken ct) =>
        _db.ReadAsync<ResourceDoc>(PermissionKitCosmosContext.ResourceId(name), PermissionKitCosmosContext.ResourcePk, ct);

    public async Task<PermissionResource?> FindByNameAsync(string name, CancellationToken ct = default)
    {
        var doc = await ReadAsync(name, ct).ConfigureAwait(false);
        return doc is null ? null : ToResource(doc);
    }

    public async Task<IReadOnlyList<PermissionResource>> ListAsync(string? search, int offset, int limit, CancellationToken ct = default)
    {
        if (limit <= 0) return Array.Empty<PermissionResource>();
        var sql = "SELECT * FROM c" + (string.IsNullOrWhiteSpace(search) ? "" : " WHERE CONTAINS(c.nameKey, @s)")
            + " ORDER BY c.nameKey OFFSET @o LIMIT @l";
        var q = new QueryDefinition(sql).WithParameter("@o", Math.Max(0, offset)).WithParameter("@l", limit);
        if (!string.IsNullOrWhiteSpace(search)) q.WithParameter("@s", search.ToLowerInvariant());
        var docs = await _db.QueryAsync<ResourceDoc>(q, PermissionKitCosmosContext.ResourcePk, ct).ConfigureAwait(false);
        return docs.Select(ToResource).ToList();
    }

    public async Task CreateAsync(PermissionResource resource, CancellationToken ct = default)
    {
        if (!await _db.CreateAsync(ToDoc(resource), PermissionKitCosmosContext.ResourcePk, ct).ConfigureAwait(false))
            throw new InvalidOperationException($"Resource '{resource.Name}' already exists.");
    }

    public async Task UpdateAsync(PermissionResource resource, CancellationToken ct = default)
    {
        var next = ToDoc(resource);
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var current = await ReadAsync(resource.Name, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Resource '{resource.Name}' does not exist.");
            if (current.Name == next.Name && current.Permissions.Count == next.Permissions.Count
                && !current.Permissions.Except(next.Permissions).Any())
                return; // nothing changed (same casing, same set)

            await _db.RemoveGrantsAsync(current.Keys.Except(next.Keys).ToList(), ct).ConfigureAwait(false);
            if (await _db.ReplaceAsync(next, next.Id, next.Pk, current.ETag, ct).ConfigureAwait(false)) return;
        }
        throw new InvalidOperationException($"Resource '{resource.Name}' kept changing while it was being updated; try again.");
    }

    public async Task DeleteAsync(string name, CancellationToken ct = default)
    {
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var current = await ReadAsync(name, ct).ConfigureAwait(false);
            if (current is null) return;
            await _db.RemoveGrantsAsync(current.Keys, ct).ConfigureAwait(false);
            if (await _db.DeleteAsync(current.Id, current.Pk, current.ETag, ct).ConfigureAwait(false)) return;
        }
        throw new InvalidOperationException($"Resource '{name}' kept changing while it was being deleted; try again.");
    }

    public async Task<IReadOnlyCollection<Permission>> FindPermissionsAsync(IEnumerable<Permission> permissions, CancellationToken ct = default)
    {
        var wanted = new HashSet<string>(permissions.Select(GrantWriter.Key));
        if (wanted.Count == 0) return Array.Empty<Permission>();
        var found = new Dictionary<string, Permission>();
        foreach (var doc in await _db.FindResourcesByKeysAsync(wanted, ct).ConfigureAwait(false))
            foreach (var declared in GrantWriter.ToPermissions(doc.Permissions))
                if (wanted.Contains(GrantWriter.Key(declared))) found[GrantWriter.Key(declared)] = declared;
        return found.Values.ToList();
    }
}
