using System;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;

namespace PermissionKit.AspNetCore;

/// <summary>
/// Lets a replacement service keep working with the service it replaces: the previous registration is captured before
/// <c>Replace</c> and instantiated on demand as the "inner" service.
/// </summary>
internal static class DescriptorChain
{
    public static ServiceDescriptor? Last(IServiceCollection services, Type serviceType) =>
        services.LastOrDefault(d => d.ServiceType == serviceType);

    public static object Create(IServiceProvider provider, ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationInstance is not null) return descriptor.ImplementationInstance;
        if (descriptor.ImplementationFactory is not null) return descriptor.ImplementationFactory(provider);
        return ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!);
    }
}
