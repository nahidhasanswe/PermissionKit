using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PermissionKit.Abstractions;

public interface IResourceManager
{
    Task<PermissionResource?> FindByNameAsync(string name, CancellationToken ct = default);
    Task<IReadOnlyList<PermissionResource>> ListAsync(string? search, int offset, int limit, CancellationToken ct = default);
    Task CreateAsync(PermissionResource resource, CancellationToken ct = default);
    Task UpdateAsync(PermissionResource resource, CancellationToken ct = default);
    Task DeleteAsync(string name, CancellationToken ct = default);
    /// <summary>Makes the store match <paramref name="resources"/>: creates, updates and removes as needed.</summary>
    Task SyncAsync(IEnumerable<PermissionResource> resources, CancellationToken ct = default);
}
