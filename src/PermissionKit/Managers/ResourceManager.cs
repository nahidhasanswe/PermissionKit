using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit;

/// <summary>
/// Any change to a resource clears the cached policies: wildcard grants are expanded from the declared permissions, and a
/// removed permission must stop being granted straight away. Checks and writes run together in the unit of work.
/// </summary>
public sealed class ResourceManager<TUserKey> : IResourceManager where TUserKey : notnull
{
    private readonly IResourceStore _store;
    private readonly IPermissionKitUnitOfWork _uow;
    private readonly IPolicyCache<TUserKey> _cache;

    public ResourceManager(IResourceStore store, IPermissionKitUnitOfWork uow, IPolicyCache<TUserKey> cache)
    {
        _store = store;
        _uow = uow;
        _cache = cache;
    }

    public Task<PermissionResource?> FindByNameAsync(string name, CancellationToken ct = default) =>
        _store.FindByNameAsync(name, ct);

    public Task<IReadOnlyList<PermissionResource>> ListAsync(string? search, int offset, int limit, CancellationToken ct = default)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit));
        return _store.ListAsync(search, offset, limit, ct);
    }

    public Task CreateAsync(PermissionResource resource, CancellationToken ct = default)
    {
        Validate(resource);
        return Mutate(async token =>
        {
            if (await _store.FindByNameAsync(resource.Name, token).ConfigureAwait(false) is not null)
                throw new PermissionValidationException($"Resource '{resource.Name}' already exists.");
            await _store.CreateAsync(resource, token).ConfigureAwait(false);
            return true;
        }, ct);
    }

    public Task UpdateAsync(PermissionResource resource, CancellationToken ct = default)
    {
        Validate(resource);
        return Mutate(async token =>
        {
            if (await _store.FindByNameAsync(resource.Name, token).ConfigureAwait(false) is null)
                throw new PermissionValidationException($"Resource '{resource.Name}' does not exist.");
            await _store.UpdateAsync(resource, token).ConfigureAwait(false);
            return true;
        }, ct);
    }

    public Task DeleteAsync(string name, CancellationToken ct = default) =>
        Mutate(async token =>
        {
            if (await _store.FindByNameAsync(name, token).ConfigureAwait(false) is null) return false;
            await _store.DeleteAsync(name, token).ConfigureAwait(false);
            return true;
        }, ct);

    public Task SyncAsync(IEnumerable<PermissionResource> resources, CancellationToken ct = default)
    {
        var desired = (resources ?? throw new ArgumentNullException(nameof(resources))).ToList();
        if (desired.Any(r => r is null)) throw new PermissionValidationException("Resources must not contain null entries.");
        foreach (var r in desired) Validate(r);

        var duplicate = desired.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new PermissionValidationException($"Resource '{duplicate.Key}' is listed more than once.");

        return Mutate(async token =>
        {
            var existing = (await _store.ListAsync(null, 0, int.MaxValue, token).ConfigureAwait(false))
                .ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);

            var changed = false;
            foreach (var resource in desired)
            {
                if (!existing.TryGetValue(resource.Name, out var current))
                {
                    await _store.CreateAsync(resource, token).ConfigureAwait(false);
                    changed = true;
                }
                else if (!PermissionDiff.Compute(current.Permissions, resource.Permissions).IsEmpty)
                {
                    await _store.UpdateAsync(resource, token).ConfigureAwait(false);
                    changed = true;
                }
            }

            var keep = new HashSet<string>(desired.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var stale in existing.Keys.Where(n => !keep.Contains(n)))
            {
                await _store.DeleteAsync(stale, token).ConfigureAwait(false);
                changed = true;
            }
            return changed;
        }, ct);
    }

    /// <summary>Runs the change in the unit of work (checks and writes together), then invalidates if it changed anything.</summary>
    private async Task Mutate(Func<CancellationToken, Task<bool>> change, CancellationToken ct)
    {
        var changed = false;
        await _uow.ExecuteQuietlyAsync(async token => changed = await change(token).ConfigureAwait(false), ct).ConfigureAwait(false);
        // The write has committed, so invalidation must not be cancelled with the request.
        if (changed) await _cache.InvalidateAllAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private static void Validate(PermissionResource resource)
    {
        if (resource is null) throw new ArgumentNullException(nameof(resource));
        if (string.IsNullOrWhiteSpace(resource.Name) || resource.Name.Contains(':') || resource.Name.Any(char.IsWhiteSpace))
            throw new PermissionValidationException("A resource name is required and must not contain ':' or whitespace.");
        if (resource.Permissions is null || resource.Permissions.Any(p => p is null))
            throw new PermissionValidationException($"Resource '{resource.Name}' has a missing permission list or a null permission.");

        var wrong = resource.Permissions
            .Where(p => !string.Equals(p.Resource, resource.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (wrong.Count > 0)
            throw new PermissionValidationException(
                $"Permissions must belong to resource '{resource.Name}': {string.Join(", ", wrong)}.", wrong);

        var duplicates = resource.Permissions.GroupBy(p => p).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicates.Count > 0)
            throw new PermissionValidationException(
                $"Duplicate permissions on resource '{resource.Name}': {string.Join(", ", duplicates)}.", duplicates);
    }
}
