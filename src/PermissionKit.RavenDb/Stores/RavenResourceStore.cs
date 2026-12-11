using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;
using PermissionKit.RavenDb.Documents;
using Raven.Client.Documents;

namespace PermissionKit.RavenDb;

/// <summary>
/// Resources and their declared permissions. Removing a permission (by update or delete) first removes it from every grant, then
/// changes the resource; all of it is one RavenDB transaction (one SaveChanges), joined to the unit of work when there is one.
/// Lookups load by id; <see cref="ListAsync"/> scans the id prefix, so no index and no stale results, but it does not see
/// resources created earlier in the same, still uncommitted unit of work.
/// </summary>
public sealed class RavenResourceStore : IResourceStore
{
    private readonly RavenSessionAccessor _accessor;

    public RavenResourceStore(RavenSessionAccessor accessor) => _accessor = accessor;

    private static PermissionResource ToResource(PkResource d) => new(d.Name, Grants.ToPermissions(d.Permissions).ToList());

    private List<string> Distinct(PermissionResource resource)
    {
        var distinct = new HashSet<Permission>(resource.Permissions).ToList();
        if (distinct.Count > _accessor.Options.MaxPermissionsPerDocument)
            throw new PermissionValidationException(
                $"A resource can declare at most {_accessor.Options.MaxPermissionsPerDocument} permissions.", distinct);
        return distinct.Select(p => p.ToString()).ToList();
    }

    public async Task<PermissionResource?> FindByNameAsync(string name, CancellationToken ct = default)
    {
        var doc = await _accessor.ReadAsync(w => w.Session.LoadAsync<PkResource>(Ids.Resource(name), ct)).ConfigureAwait(false);
        return doc is null ? null : ToResource(doc);
    }

    public Task<IReadOnlyList<PermissionResource>> ListAsync(string? search, int offset, int limit, CancellationToken ct = default) =>
        _accessor.ReadAsync<IReadOnlyList<PermissionResource>>(async w =>
        {
            if (limit <= 0 || offset < 0) return Array.Empty<PermissionResource>();
            var session = w.Session;
            var needle = string.IsNullOrWhiteSpace(search) ? null : search.ToLowerInvariant();
            var result = new List<PermissionResource>();
            if (needle is null)
            {
                // The server pages by id: a straight window.
                for (var start = offset; result.Count < limit; start += 1024)
                {
                    var take = (int)Math.Min(1024, (long)limit - result.Count);
                    var page = (await session.Advanced.LoadStartingWithAsync<PkResource>(Ids.ResourcePrefix, start: start, pageSize: take, token: ct).ConfigureAwait(false)).ToList();
                    result.AddRange(page.Select(ToResource));
                    if (page.Count < take) break;
                }
                return result;
            }
            var skipped = 0;
            for (var start = 0; result.Count < limit; start += 1024)
            {
                var page = (await session.Advanced.LoadStartingWithAsync<PkResource>(Ids.ResourcePrefix, start: start, pageSize: 1024, token: ct).ConfigureAwait(false)).ToList();
                foreach (var doc in page.Where(d => d.Name.ToLowerInvariant().Contains(needle)))
                {
                    if (skipped < offset) { skipped++; continue; }
                    if (result.Count < limit) result.Add(ToResource(doc));
                }
                if (page.Count < 1024) break;
            }
            return result;
        });

    public Task CreateAsync(PermissionResource resource, CancellationToken ct = default)
    {
        var permissions = Distinct(resource);
        return _accessor.WriteAsync(async w =>
        {
            var id = Ids.Resource(resource.Name);
            if (await w.Session.LoadAsync<PkResource>(id, ct).ConfigureAwait(false) is not null)
                throw new InvalidOperationException($"Resource '{resource.Name}' already exists.");
            // Optimistic concurrency stores a new document as "must not exist yet", so a racing creator fails the save.
            await w.Session.StoreAsync(new PkResource { Id = id, Name = resource.Name, Permissions = permissions }, id, ct).ConfigureAwait(false);
        }, ct);
    }

    public Task UpdateAsync(PermissionResource resource, CancellationToken ct = default)
    {
        var next = Distinct(resource);
        return _accessor.WriteAsync(async w =>
        {
            var current = await w.Session.LoadAsync<PkResource>(Ids.Resource(resource.Name), ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Resource '{resource.Name}' does not exist.");
            if (current.Name == resource.Name && current.Permissions.Count == next.Count && !current.Permissions.Except(next).Any())
                return; // nothing changed (same casing, same set)
            var nextKeys = next.Select(p => p.ToLowerInvariant()).ToHashSet();
            await Grants.RemoveAsync(w, current.Permissions.Select(p => p.ToLowerInvariant()).Where(k => !nextKeys.Contains(k)).ToList(), ct).ConfigureAwait(false);
            current.Name = resource.Name;
            current.Permissions = next;
        }, ct);
    }

    public Task DeleteAsync(string name, CancellationToken ct = default) =>
        _accessor.WriteAsync(async w =>
        {
            var current = await w.Session.LoadAsync<PkResource>(Ids.Resource(name), ct).ConfigureAwait(false);
            if (current is null) return;
            await Grants.RemoveAsync(w, current.Permissions.Select(p => p.ToLowerInvariant()).ToList(), ct).ConfigureAwait(false);
            w.Session.Delete(current);
        }, ct);

    public async Task<IReadOnlyCollection<Permission>> FindPermissionsAsync(IEnumerable<Permission> permissions, CancellationToken ct = default)
    {
        var wanted = permissions.ToList();
        if (wanted.Count == 0) return Array.Empty<Permission>();
        return await _accessor.ReadAsync<IReadOnlyCollection<Permission>>(async w =>
        {
            var resources = await Grants.LoadResourcesAsync(w, wanted).ConfigureAwait(false);
            var wantedKeys = new HashSet<string>(wanted.Select(Grants.Key));
            var found = new Dictionary<string, Permission>();
            foreach (var doc in resources.Values)
                foreach (var declared in Grants.ToPermissions(doc.Permissions))
                    if (wantedKeys.Contains(Grants.Key(declared))) found[Grants.Key(declared)] = declared;
            return found.Values.ToList();
        }).ConfigureAwait(false);
    }
}
