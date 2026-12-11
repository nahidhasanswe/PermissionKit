using System;
using System.Linq;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using PermissionKit;
using PermissionKit.Abstractions;

namespace Microsoft.Extensions.DependencyInjection;

public static class PermissionKitServiceCollectionExtensions
{
    /// <summary>
    /// Registers PermissionKit's managers, evaluator and (memory) cache. Stores must be added on the returned builder.
    /// </summary>
    /// <typeparam name="TUserKey">Type of the host's user key (string, int, Guid, ...).</typeparam>
    public static PermissionKitBuilder<TUserKey> AddPermissionKit<TUserKey>(
        this IServiceCollection services, Action<PermissionKitOptions>? configure = null)
        where TUserKey : notnull
    {
        ArgumentNullException.ThrowIfNull(services);

        // The managers, evaluator and caches are bound to one user-key type; a second type would silently share the
        // first one's cache, so refuse it instead of letting invalidation miss.
        var existing = services.FirstOrDefault(d => d.ServiceType == typeof(IPrincipalPermissionEvaluator));
        if (existing is not null && existing.ImplementationType != typeof(PrincipalPermissionEvaluator<TUserKey>))
            throw new InvalidOperationException(
                "AddPermissionKit was already called with a different user-key type. One container supports one user-key type.");

        var options = services.AddOptions<PermissionKitOptions>();
        if (configure is not null) options.Configure(configure);

        services.AddMemoryCache();
        services.TryAddSingleton<IPolicyCache<TUserKey>, MemoryPolicyCache<TUserKey>>();
        services.TryAddSingleton<IUserKeyAccessor<TUserKey>, ClaimsUserKeyAccessor<TUserKey>>();
        services.TryAddSingleton<IPolicyInvalidator, PolicyInvalidator<TUserKey>>();
        services.TryAddScoped<IPermissionKitUnitOfWork, NoOpUnitOfWork>();

        services.TryAddScoped<IResourceManager, ResourceManager<TUserKey>>();
        services.TryAddScoped<IDefaultPermissionManager, DefaultPermissionManager<TUserKey>>();
        services.TryAddScoped<IRolePermissionManager, RolePermissionManager<TUserKey>>();
        services.TryAddScoped<IUserPermissionManager<TUserKey>, UserPermissionManager<TUserKey>>();
        services.TryAddScoped<IPolicyEvaluator<TUserKey>, DefaultPolicyEvaluator<TUserKey>>();
        services.TryAddScoped<IPermissionChecker<TUserKey>, PermissionChecker<TUserKey>>();
        services.TryAddScoped<IPrincipalPermissionEvaluator, PrincipalPermissionEvaluator<TUserKey>>();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, PermissionKitStartupValidator<TUserKey>>());

        return new PermissionKitBuilder<TUserKey>(services);
    }
}
