using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit;

public sealed class DefaultPermissionManager<TUserKey> : IDefaultPermissionManager where TUserKey : notnull
{
    private readonly IResourceStore _resources;
    private readonly IDefaultPermissionStore _store;
    private readonly IPermissionKitUnitOfWork _uow;
    private readonly IPolicyCache<TUserKey> _cache;

    public DefaultPermissionManager(
        IResourceStore resources, IDefaultPermissionStore store, IPermissionKitUnitOfWork uow, IPolicyCache<TUserKey> cache)
    {
        _resources = resources;
        _store = store;
        _uow = uow;
        _cache = cache;
    }

    public Task<IReadOnlyCollection<Permission>> GetAsync(CancellationToken ct = default) => _store.GetPermissionsAsync(ct);

    public async Task SetAsync(IEnumerable<Permission> permissions, CancellationToken ct = default)
    {
        var wanted = ManagerGuards.Permissions(permissions);

        var changed = false;
        await _uow.ExecuteQuietlyAsync(async token =>
        {
            changed = false; // a retried attempt starts over
            var desired = await PermissionValidation.EnsureExistAsync(_resources, wanted, token).ConfigureAwait(false);
            var current = await _store.GetPermissionsAsync(token).ConfigureAwait(false);
            if (PermissionDiff.Compute(current, desired).IsEmpty) return;

            await _store.SetPermissionsAsync(desired, token).ConfigureAwait(false);
            changed = true;
        }, ct).ConfigureAwait(false);

        // Defaults apply to everyone, so every cached policy is suspect.
        if (changed) await _cache.InvalidateAllAsync(CancellationToken.None).ConfigureAwait(false);
    }
}
