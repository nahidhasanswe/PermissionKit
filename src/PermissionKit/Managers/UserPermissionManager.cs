using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit;

public sealed class UserPermissionManager<TUserKey> : IUserPermissionManager<TUserKey> where TUserKey : notnull
{
    private readonly IResourceStore _resources;
    private readonly IUserPermissionStore<TUserKey> _store;
    private readonly IPermissionKitUnitOfWork _uow;
    private readonly IPolicyCache<TUserKey> _cache;

    public UserPermissionManager(
        IResourceStore resources, IUserPermissionStore<TUserKey> store, IPermissionKitUnitOfWork uow, IPolicyCache<TUserKey> cache)
    {
        _resources = resources;
        _store = store;
        _uow = uow;
        _cache = cache;
    }

    public Task<IReadOnlyCollection<Permission>> GetAsync(TUserKey userId, CancellationToken ct = default) =>
        _store.GetPermissionsAsync(userId, ct);

    public async Task SetAsync(TUserKey userId, IEnumerable<Permission> permissions, CancellationToken ct = default)
    {
        var wanted = ManagerGuards.Permissions(permissions);

        var changed = false;
        await _uow.ExecuteQuietlyAsync(async token =>
        {
            changed = false; // a retried attempt starts over
            var desired = await PermissionValidation.EnsureExistAsync(_resources, wanted, token).ConfigureAwait(false);
            var current = await _store.GetPermissionsAsync(userId, token).ConfigureAwait(false);
            if (PermissionDiff.Compute(current, desired).IsEmpty) return;

            await _store.SetPermissionsAsync(userId, desired, token).ConfigureAwait(false);
            changed = true;
        }, ct).ConfigureAwait(false);

        // Committed: invalidate regardless of the request's cancellation, or a revoked permission would stay cached.
        if (changed) await _cache.InvalidateUserAsync(userId, CancellationToken.None).ConfigureAwait(false);
    }

    public async Task RemoveAsync(TUserKey userId, CancellationToken ct = default)
    {
        await _uow.ExecuteQuietlyAsync(token => _store.RemoveAsync(userId, token), ct).ConfigureAwait(false);
        await _cache.InvalidateUserAsync(userId, CancellationToken.None).ConfigureAwait(false);
    }
}
