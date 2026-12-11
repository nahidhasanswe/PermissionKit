using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit.InMemory;

/// <summary>Test helper standing in for the host's user/role system.</summary>
public sealed class InMemoryUserRoleResolver<TUserKey> : IUserRoleResolver<TUserKey> where TUserKey : notnull
{
    private readonly object _gate = new();
    private readonly Dictionary<TUserKey, string[]> _roles = new();

    public void SetRoles(TUserKey userId, params string[] roleKeys)
    {
        lock (_gate) _roles[userId] = roleKeys;
    }

    public Task<IReadOnlyCollection<string>> GetRolesAsync(TUserKey userId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            IReadOnlyCollection<string> result = _roles.TryGetValue(userId, out var r) ? r.ToList() : Array.Empty<string>();
            return Task.FromResult(result);
        }
    }
}
