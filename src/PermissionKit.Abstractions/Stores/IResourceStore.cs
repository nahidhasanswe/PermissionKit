using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PermissionKit.Abstractions;

public interface IResourceStore
{
    Task<PermissionResource?> FindByNameAsync(string name, CancellationToken ct = default);
    Task<IReadOnlyList<PermissionResource>> ListAsync(string? search, int offset, int limit, CancellationToken ct = default);
    Task CreateAsync(PermissionResource resource, CancellationToken ct = default);
    /// <summary>Replaces the permission list of an existing resource.</summary>
    Task UpdateAsync(PermissionResource resource, CancellationToken ct = default);
    Task DeleteAsync(string name, CancellationToken ct = default);
    /// <summary>Returns the subset of <paramref name="permissions"/> that exist in the store.</summary>
    Task<IReadOnlyCollection<Permission>> FindPermissionsAsync(IEnumerable<Permission> permissions, CancellationToken ct = default);
}
