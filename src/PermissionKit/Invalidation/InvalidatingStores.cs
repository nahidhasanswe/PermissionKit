using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit;

// Each wrapper passes reads through and, after a write returns, flushes the whole policy cache. This covers code that
// writes to a store directly instead of through a manager (the managers suppress it: see InvalidationScope). The flush
// is not cancelled with the caller: the write has already happened.

internal abstract class InvalidatingStoreBase
{
    private readonly IPolicyInvalidator _invalidator;

    protected InvalidatingStoreBase(IPolicyInvalidator invalidator) => _invalidator = invalidator;

    protected async Task Written(Task write)
    {
        await write.ConfigureAwait(false);
        if (!InvalidationScope.IsSuppressed) await _invalidator.InvalidateAllAsync().ConfigureAwait(false);
    }
}

internal sealed class InvalidatingResourceStore : InvalidatingStoreBase, IResourceStore
{
    private readonly IResourceStore _inner;

    public InvalidatingResourceStore(IResourceStore inner, IPolicyInvalidator invalidator) : base(invalidator) => _inner = inner;

    public Task<PermissionResource?> FindByNameAsync(string name, CancellationToken ct = default) => _inner.FindByNameAsync(name, ct);

    public Task<IReadOnlyList<PermissionResource>> ListAsync(string? search, int offset, int limit, CancellationToken ct = default) =>
        _inner.ListAsync(search, offset, limit, ct);

    public Task CreateAsync(PermissionResource resource, CancellationToken ct = default) => Written(_inner.CreateAsync(resource, ct));

    public Task UpdateAsync(PermissionResource resource, CancellationToken ct = default) => Written(_inner.UpdateAsync(resource, ct));

    public Task DeleteAsync(string name, CancellationToken ct = default) => Written(_inner.DeleteAsync(name, ct));

    public Task<IReadOnlyCollection<Permission>> FindPermissionsAsync(IEnumerable<Permission> permissions, CancellationToken ct = default) =>
        _inner.FindPermissionsAsync(permissions, ct);
}

internal sealed class InvalidatingRolePermissionStore : InvalidatingStoreBase, IRolePermissionStore
{
    private readonly IRolePermissionStore _inner;

    public InvalidatingRolePermissionStore(IRolePermissionStore inner, IPolicyInvalidator invalidator) : base(invalidator) => _inner = inner;

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(string roleKey, CancellationToken ct = default) =>
        _inner.GetPermissionsAsync(roleKey, ct);

    public Task<IReadOnlyCollection<RolePermissions>> GetPermissionsAsync(IEnumerable<string> roleKeys, CancellationToken ct = default) =>
        _inner.GetPermissionsAsync(roleKeys, ct);

    public Task SetPermissionsAsync(string roleKey, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        Written(_inner.SetPermissionsAsync(roleKey, permissions, ct));

    public Task RemoveRoleAsync(string roleKey, CancellationToken ct = default) => Written(_inner.RemoveRoleAsync(roleKey, ct));

    public Task<IReadOnlyCollection<string>> ListRolesAsync(CancellationToken ct = default) => _inner.ListRolesAsync(ct);
}

internal sealed class InvalidatingUserPermissionStore<TUserKey> : InvalidatingStoreBase, IUserPermissionStore<TUserKey>
{
    private readonly IUserPermissionStore<TUserKey> _inner;

    public InvalidatingUserPermissionStore(IUserPermissionStore<TUserKey> inner, IPolicyInvalidator invalidator) : base(invalidator) =>
        _inner = inner;

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(TUserKey userId, CancellationToken ct = default) =>
        _inner.GetPermissionsAsync(userId, ct);

    public Task SetPermissionsAsync(TUserKey userId, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        Written(_inner.SetPermissionsAsync(userId, permissions, ct));

    public Task RemoveAsync(TUserKey userId, CancellationToken ct = default) => Written(_inner.RemoveAsync(userId, ct));
}

internal sealed class InvalidatingDefaultPermissionStore : InvalidatingStoreBase, IDefaultPermissionStore
{
    private readonly IDefaultPermissionStore _inner;

    public InvalidatingDefaultPermissionStore(IDefaultPermissionStore inner, IPolicyInvalidator invalidator) : base(invalidator) => _inner = inner;

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(CancellationToken ct = default) => _inner.GetPermissionsAsync(ct);

    public Task SetPermissionsAsync(IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        Written(_inner.SetPermissionsAsync(permissions, ct));
}
