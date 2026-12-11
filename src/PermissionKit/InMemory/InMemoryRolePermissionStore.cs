using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit.InMemory;

public sealed class InMemoryRolePermissionStore : IRolePermissionStore
{
    private readonly InMemoryStoreData _data;

    public InMemoryRolePermissionStore(InMemoryStoreData data) => _data = data;

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(string roleKey, CancellationToken ct = default)
    {
        lock (_data.Gate)
        {
            IReadOnlyCollection<Permission> result = _data.Roles.TryGetValue(roleKey, out var set)
                ? set.ToList() : Array.Empty<Permission>();
            return Task.FromResult(result);
        }
    }

    public Task<IReadOnlyCollection<RolePermissions>> GetPermissionsAsync(IEnumerable<string> roleKeys, CancellationToken ct = default)
    {
        lock (_data.Gate)
        {
            IReadOnlyCollection<RolePermissions> result = roleKeys.Distinct()
                .Where(_data.Roles.ContainsKey)
                .Select(k => new RolePermissions(k, _data.Roles[k].ToList()))
                .ToList();
            return Task.FromResult(result);
        }
    }

    public Task SetPermissionsAsync(string roleKey, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default)
    {
        lock (_data.Gate)
        {
            _data.EnsureDeclared(permissions);
            if (permissions.Count == 0) _data.Roles.Remove(roleKey);
            else _data.Roles[roleKey] = new HashSet<Permission>(permissions);
        }
        return Task.CompletedTask;
    }

    public Task RemoveRoleAsync(string roleKey, CancellationToken ct = default)
    {
        lock (_data.Gate) _data.Roles.Remove(roleKey);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyCollection<string>> ListRolesAsync(CancellationToken ct = default)
    {
        lock (_data.Gate)
        {
            IReadOnlyCollection<string> keys = _data.Roles.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            return Task.FromResult(keys);
        }
    }
}
