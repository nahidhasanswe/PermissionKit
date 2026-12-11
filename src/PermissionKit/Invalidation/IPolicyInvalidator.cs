using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit;

/// <summary>Non-generic way for the store wrappers to flush the policy cache of whatever user-key type is configured.</summary>
internal interface IPolicyInvalidator
{
    Task InvalidateAllAsync();
}

internal sealed class PolicyInvalidator<TUserKey> : IPolicyInvalidator where TUserKey : notnull
{
    private readonly IPolicyCache<TUserKey> _cache;

    public PolicyInvalidator(IPolicyCache<TUserKey> cache) => _cache = cache;

    public Task InvalidateAllAsync() => _cache.InvalidateAllAsync(System.Threading.CancellationToken.None);
}
