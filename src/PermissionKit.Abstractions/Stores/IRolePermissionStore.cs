using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PermissionKit.Abstractions;

public interface IRolePermissionStore
{
    Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(string roleKey, CancellationToken ct = default);
    /// <summary>Batch read. Roles without permissions may be omitted from the result.</summary>
    Task<IReadOnlyCollection<RolePermissions>> GetPermissionsAsync(IEnumerable<string> roleKeys, CancellationToken ct = default);
    /// <summary>Replaces the role's permission set.</summary>
    Task SetPermissionsAsync(string roleKey, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default);
    Task RemoveRoleAsync(string roleKey, CancellationToken ct = default);
    /// <summary>Role keys that currently have at least one permission.</summary>
    Task<IReadOnlyCollection<string>> ListRolesAsync(CancellationToken ct = default);
}
