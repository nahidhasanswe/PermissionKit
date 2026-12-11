using System;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PermissionKit;
using PermissionKit.Abstractions;

namespace Microsoft.Extensions.DependencyInjection;

public static class PermissionKitStoreInvalidationExtensions
{
    /// <summary>
    /// Wraps the registered resource, role, user and default stores so that any write made to them directly (not through a
    /// manager) flushes the policy cache. Store packages call this after registering their stores; calling it again is
    /// harmless. Writes made outside these stores (raw SQL, another application) cannot be seen.
    /// </summary>
    public static IServiceCollection AddStoreCacheInvalidation(this IServiceCollection services, Type userKeyType)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(userKeyType);

        Wrap(services, typeof(IResourceStore), (inner, inv) => new InvalidatingResourceStore((IResourceStore)inner, inv));
        Wrap(services, typeof(IRolePermissionStore), (inner, inv) => new InvalidatingRolePermissionStore((IRolePermissionStore)inner, inv));
        Wrap(services, typeof(IDefaultPermissionStore), (inner, inv) => new InvalidatingDefaultPermissionStore((IDefaultPermissionStore)inner, inv));
        WrapUserStore(services, userKeyType);
        return services;
    }

    internal static void WrapUserStore(IServiceCollection services, Type userKeyType) =>
        Wrap(services, typeof(IUserPermissionStore<>).MakeGenericType(userKeyType),
            (inner, inv) => Activator.CreateInstance(typeof(InvalidatingUserPermissionStore<>).MakeGenericType(userKeyType), inner, inv)!);

    internal static void Wrap(IServiceCollection services, Type serviceType, Func<object, IPolicyInvalidator, object> create)
    {
        var index = -1;
        for (var i = services.Count - 1; i >= 0 && index < 0; i--)
            if (services[i].ServiceType == serviceType && !services[i].IsKeyedService) index = i;
        if (index < 0) return;

        var original = services[index];
        if (original.ImplementationFactory?.Target is Wrapper) return; // already wrapped

        // The original registration moves under a private key, so the container still builds and disposes it as before.
        var key = new object();
        var lifetime = original.Lifetime;
        ServiceDescriptor inner;
        if (original.ImplementationType is not null)
            inner = new ServiceDescriptor(serviceType, key, original.ImplementationType, lifetime);
        else if (original.ImplementationFactory is not null)
        {
            var factory = original.ImplementationFactory;
            inner = new ServiceDescriptor(serviceType, key, (sp, _) => factory(sp), lifetime);
        }
        else
            inner = new ServiceDescriptor(serviceType, key, original.ImplementationInstance!);

        var wrapper = new Wrapper(serviceType, key, create);
        services[index] = new ServiceDescriptor(serviceType, wrapper.Create, lifetime);
        services.Add(inner);
    }

    private sealed class Wrapper
    {
        private readonly Type _serviceType;
        private readonly object _key;
        private readonly Func<object, IPolicyInvalidator, object> _create;

        public Wrapper(Type serviceType, object key, Func<object, IPolicyInvalidator, object> create)
        {
            _serviceType = serviceType;
            _key = key;
            _create = create;
        }

        public object Create(IServiceProvider sp) =>
            _create(sp.GetRequiredKeyedService(_serviceType, _key), sp.GetRequiredService<IPolicyInvalidator>());
    }
}
