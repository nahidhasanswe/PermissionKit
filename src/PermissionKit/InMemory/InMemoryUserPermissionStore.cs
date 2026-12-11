using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit.InMemory;

public sealed class InMemoryUserPermissionStore<TUserKey> : IUserPermissionStore<TUserKey> where TUserKey : notnull
{
    private readonly InMemoryStoreData _data;

    public InMemoryUserPermissionStore(InMemoryStoreData data) => _data = data;

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(TUserKey userId, CancellationToken ct = default)
    {
        lock (_data.Gate)
        {
            IReadOnlyCollection<Permission> result = _data.Users.TryGetValue(userId, out var set)
                ? set.ToList() : Array.Empty<Permission>();
            return Task.FromResult(result);
        }
    }

    public Task SetPermissionsAsync(TUserKey userId, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default)
    {
        lock (_data.Gate)
        {
            _data.EnsureDeclared(permissions);
            if (permissions.Count == 0) _data.Users.Remove(userId);
            else _data.Users[userId] = new HashSet<Permission>(permissions);
        }
        return Task.CompletedTask;
    }

    public Task RemoveAsync(TUserKey userId, CancellationToken ct = default)
    {
        lock (_data.Gate) _data.Users.Remove(userId);
        return Task.CompletedTask;
    }
}
