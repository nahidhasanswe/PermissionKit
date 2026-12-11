using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PermissionKit.Abstractions;

namespace PermissionKit;

/// <summary>Fails host startup, with a readable message, when a required store is not registered.</summary>
public sealed class PermissionKitStartupValidator<TUserKey> : IHostedService where TUserKey : notnull
{
    private readonly IServiceProviderIsService _services;

    public PermissionKitStartupValidator(IServiceProviderIsService services) => _services = services;

    public static IReadOnlyList<Type> RequiredServices { get; } = new[]
    {
        typeof(IResourceStore),
        typeof(IRolePermissionStore),
        typeof(IUserPermissionStore<TUserKey>),
        typeof(IDefaultPermissionStore),
    };

    public static IReadOnlyList<Type> FindMissing(IServiceProviderIsService services)
    {
        var missing = RequiredServices.Where(t => !services.IsService(t)).ToList();
        if (services.IsService(typeof(DistributedCacheRequirement)) && !services.IsService(typeof(IDistributedCache)))
            missing.Add(typeof(IDistributedCache));
        return missing;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var missing = FindMissing(_services);
        if (missing.Count > 0)
            throw new InvalidOperationException(
                "PermissionKit is missing required registrations: " +
                string.Join(", ", missing.Select(t => t.Name)) +
                ". Add them with AddEntityFrameworkStores/AddInMemoryStores or the AddXxxStore<T>() builder methods.");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
