using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit.InMemory;

/// <summary>Thread-safe in-memory store for tests and prototypes; also the reference for custom stores.</summary>
public sealed class InMemoryResourceStore : IResourceStore
{
    private readonly InMemoryStoreData _data;

    public InMemoryResourceStore(InMemoryStoreData data) => _data = data;

    public Task<PermissionResource?> FindByNameAsync(string name, CancellationToken ct = default)
    {
        lock (_data.Gate) return Task.FromResult(_data.Resources.TryGetValue(name, out var r) ? r : null);
    }

    public Task<IReadOnlyList<PermissionResource>> ListAsync(string? search, int offset, int limit, CancellationToken ct = default)
    {
        lock (_data.Gate)
        {
            IEnumerable<PermissionResource> query = _data.Resources.Values;
            if (!string.IsNullOrWhiteSpace(search))
                query = query.Where(r => r.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
            IReadOnlyList<PermissionResource> page = query
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Skip(offset).Take(limit).ToList();
            return Task.FromResult(page);
        }
    }

    public Task CreateAsync(PermissionResource resource, CancellationToken ct = default)
    {
        lock (_data.Gate)
        {
            if (!_data.Resources.TryAdd(resource.Name, Copy(resource)))
                throw new InvalidOperationException($"Resource '{resource.Name}' already exists.");
        }
        return Task.CompletedTask;
    }

    public Task UpdateAsync(PermissionResource resource, CancellationToken ct = default)
    {
        lock (_data.Gate)
        {
            if (!_data.Resources.ContainsKey(resource.Name))
                throw new InvalidOperationException($"Resource '{resource.Name}' does not exist.");
            _data.Resources[resource.Name] = Copy(resource);
            _data.PruneGrants(); // permissions removed from the resource lose their grants
        }
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string name, CancellationToken ct = default)
    {
        lock (_data.Gate)
        {
            if (_data.Resources.Remove(name)) _data.PruneGrants();
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyCollection<Permission>> FindPermissionsAsync(IEnumerable<Permission> permissions, CancellationToken ct = default)
    {
        lock (_data.Gate)
        {
            var known = _data.DeclaredPermissions();
            IReadOnlyCollection<Permission> found = permissions.Where(known.Contains).Distinct().ToList();
            return Task.FromResult(found);
        }
    }

    // Own the data: later changes to the caller's collection must not bypass the lock.
    private static PermissionResource Copy(PermissionResource r) => new(r.Name, r.Permissions.ToList());
}
