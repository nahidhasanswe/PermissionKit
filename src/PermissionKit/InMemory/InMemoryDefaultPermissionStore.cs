using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit.InMemory;

public sealed class InMemoryDefaultPermissionStore : IDefaultPermissionStore
{
    private readonly InMemoryStoreData _data;

    public InMemoryDefaultPermissionStore(InMemoryStoreData data) => _data = data;

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(CancellationToken ct = default)
    {
        lock (_data.Gate)
        {
            IReadOnlyCollection<Permission> result = _data.Defaults.ToList();
            return Task.FromResult(result);
        }
    }

    public Task SetPermissionsAsync(IReadOnlyCollection<Permission> permissions, CancellationToken ct = default)
    {
        lock (_data.Gate)
        {
            _data.EnsureDeclared(permissions);
            _data.Defaults = new HashSet<Permission>(permissions);
        }
        return Task.CompletedTask;
    }
}
