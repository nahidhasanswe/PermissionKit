using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit;

public sealed class RolePermissionManager<TUserKey> : IRolePermissionManager where TUserKey : notnull
{
    private readonly IResourceStore _resources;
    private readonly IRolePermissionStore _store;
    private readonly IPermissionKitUnitOfWork _uow;
    private readonly IPolicyCache<TUserKey> _cache;

    public RolePermissionManager(
        IResourceStore resources, IRolePermissionStore store, IPermissionKitUnitOfWork uow, IPolicyCache<TUserKey> cache)
    {
        _resources = resources;
        _store = store;
        _uow = uow;
        _cache = cache;
    }

    public Task<IReadOnlyCollection<Permission>> GetAsync(string roleKey, CancellationToken ct = default)
    {
        ManagerGuards.RoleKey(roleKey);
        return _store.GetPermissionsAsync(roleKey, ct);
    }

    public async Task SetAsync(string roleKey, IEnumerable<Permission> permissions, CancellationToken ct = default)
    {
        ManagerGuards.RoleKey(roleKey);
        var wanted = ManagerGuards.Permissions(permissions);

        var changed = false;
        // Validation, diff and write share one unit of work, so a concurrent resource change cannot slip in between.
        await _uow.ExecuteQuietlyAsync(async token =>
        {
            changed = false; // a retried attempt starts over
            var desired = await PermissionValidation.EnsureExistAsync(_resources, wanted, token).ConfigureAwait(false);
            var current = await _store.GetPermissionsAsync(roleKey, token).ConfigureAwait(false);
            if (PermissionDiff.Compute(current, desired).IsEmpty) return;

            await _store.SetPermissionsAsync(roleKey, desired, token).ConfigureAwait(false);
            changed = true;
        }, ct).ConfigureAwait(false);

        // Any user may hold this role, so every cached policy is suspect. The write has committed, so invalidation must
        // not be cancelled with the request; otherwise a revoked permission would stay cached until it expires.
        if (changed) await _cache.InvalidateAllAsync(CancellationToken.None).ConfigureAwait(false);
    }

    public async Task RemoveRoleAsync(string roleKey, CancellationToken ct = default)
    {
        ManagerGuards.RoleKey(roleKey);
        await _uow.ExecuteQuietlyAsync(token => _store.RemoveRoleAsync(roleKey, token), ct).ConfigureAwait(false);
        await _cache.InvalidateAllAsync(CancellationToken.None).ConfigureAwait(false);
    }
}
