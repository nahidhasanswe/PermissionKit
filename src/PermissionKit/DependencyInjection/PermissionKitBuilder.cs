using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;
using PermissionKit.InMemory;

namespace PermissionKit;

/// <summary>
/// Configures PermissionKit's pluggable pieces. Each <c>AddXxx</c> call replaces any earlier registration of the
/// same piece, so the last call wins.
/// </summary>
public sealed class PermissionKitBuilder<TUserKey> : IPermissionKitBuilder where TUserKey : notnull
{
    public PermissionKitBuilder(IServiceCollection services) => Services = services;

    public IServiceCollection Services { get; }

    public Type UserKeyType => typeof(TUserKey);

    public PermissionKitBuilder<TUserKey> AddResourceStore<T>(ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where T : class, IResourceStore => ReplaceStore<IResourceStore, T>(lifetime);

    public PermissionKitBuilder<TUserKey> AddRolePermissionStore<T>(ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where T : class, IRolePermissionStore => ReplaceStore<IRolePermissionStore, T>(lifetime);

    public PermissionKitBuilder<TUserKey> AddUserPermissionStore<T>(ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where T : class, IUserPermissionStore<TUserKey> => ReplaceStore<IUserPermissionStore<TUserKey>, T>(lifetime);

    public PermissionKitBuilder<TUserKey> AddDefaultPermissionStore<T>(ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where T : class, IDefaultPermissionStore => ReplaceStore<IDefaultPermissionStore, T>(lifetime);

    /// <summary>Optional. Without it, roles are read from the principal's role claims.</summary>
    public PermissionKitBuilder<TUserKey> AddUserRoleResolver<T>(ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where T : class, IUserRoleResolver<TUserKey> => Replace<IUserRoleResolver<TUserKey>, T>(lifetime);

    public PermissionKitBuilder<TUserKey> AddUnitOfWork<T>(ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where T : class, IPermissionKitUnitOfWork => Replace<IPermissionKitUnitOfWork, T>(lifetime);

    public PermissionKitBuilder<TUserKey> AddUserKeyAccessor<T>(ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where T : class, IUserKeyAccessor<TUserKey> => Replace<IUserKeyAccessor<TUserKey>, T>(lifetime);

    /// <summary>Uses a custom parser for the user-key claim instead of the type converter.</summary>
    public PermissionKitBuilder<TUserKey> UseUserKeyParser(UserKeyParser<TUserKey> parser)
    {
        Services.Replace(ServiceDescriptor.Singleton<IUserKeyAccessor<TUserKey>>(sp =>
            new ClaimsUserKeyAccessor<TUserKey>(sp.GetRequiredService<IOptions<PermissionKitOptions>>(), parser)));
        return this;
    }

    /// <summary>Caches policies in the host's <c>IDistributedCache</c> (which must be registered) instead of memory.</summary>
    public PermissionKitBuilder<TUserKey> AddDistributedCache()
    {
        Services.Replace(ServiceDescriptor.Singleton<IPolicyCache<TUserKey>, DistributedPolicyCache<TUserKey>>());
        Services.TryAddSingleton<DistributedCacheRequirement>(); // lets the startup validator insist on an IDistributedCache
        return this;
    }

    /// <summary>Registers singleton in-memory stores. For tests and prototypes only.</summary>
    public PermissionKitBuilder<TUserKey> AddInMemoryStores()
    {
        Services.TryAddSingleton<InMemoryStoreData>(); // shared by the four stores so that removing a permission removes its grants
        AddResourceStore<InMemoryResourceStore>(ServiceLifetime.Singleton);
        AddRolePermissionStore<InMemoryRolePermissionStore>(ServiceLifetime.Singleton);
        AddUserPermissionStore<InMemoryUserPermissionStore<TUserKey>>(ServiceLifetime.Singleton);
        AddDefaultPermissionStore<InMemoryDefaultPermissionStore>(ServiceLifetime.Singleton);
        return this;
    }

    /// <summary>Registers a store and wraps it so that direct writes to it flush the policy cache.</summary>
    private PermissionKitBuilder<TUserKey> ReplaceStore<TService, TImplementation>(ServiceLifetime lifetime)
        where TService : class where TImplementation : class, TService
    {
        Replace<TService, TImplementation>(lifetime);
        Services.AddStoreCacheInvalidation(UserKeyType);
        return this;
    }

    private PermissionKitBuilder<TUserKey> Replace<TService, TImplementation>(ServiceLifetime lifetime)
        where TService : class where TImplementation : class, TService
    {
        Services.Replace(new ServiceDescriptor(typeof(TService), typeof(TImplementation), lifetime));
        return this;
    }
}

/// <summary>Registered by <c>AddDistributedCache()</c>; its presence tells the startup validator to require an IDistributedCache.</summary>
internal sealed class DistributedCacheRequirement
{
}
