using System;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PermissionKit;
using PermissionKit.Abstractions;
using PermissionKit.CosmosDb;

namespace Microsoft.Extensions.DependencyInjection;

public static class PermissionKitCosmosBuilderExtensions
{
    /// <summary>
    /// Stores resources and grants in one container of the given Cosmos database (partition key <c>/pk</c>). Cosmos has no
    /// cross-partition transactions, so the unit of work only retries on 412/409 (see <see cref="CosmosPermissionKitUnitOfWork"/>).
    /// Returns the non-generic builder, so call typed methods such as <c>AddDistributedCache()</c> before this one.
    /// Cosmos has no migrations: call <see cref="PermissionKitCosmosInitializer.EnsureContainersAsync"/> once, or set
    /// <see cref="PermissionKitCosmosOptions.EnsureContainersOnStartup"/>. The container never disposes your <c>CosmosClient</c>.
    /// </summary>
    public static IPermissionKitBuilder AddCosmosDbStores(
        this IPermissionKitBuilder builder, Database database, Action<PermissionKitCosmosOptions>? configure = null) =>
        builder.AddCosmosDbStores(_ => database, configure);

    public static IPermissionKitBuilder AddCosmosDbStores(
        this IPermissionKitBuilder builder, Func<IServiceProvider, Database> database, Action<PermissionKitCosmosOptions>? configure = null)
    {
        var services = builder.Services;
        var options = new PermissionKitCosmosOptions();
        configure?.Invoke(options);
        services.Configure<PermissionKitCosmosOptions>(o =>
        {
            o.ContainerName = options.ContainerName;
            o.MaxPermissionsPerDocument = options.MaxPermissionsPerDocument;
            o.ContainerThroughput = options.ContainerThroughput;
            o.EnsureContainersOnStartup = options.EnsureContainersOnStartup;
        });

        // Database is not CosmosClient, and the client itself is deliberately not registered: the container would dispose
        // a client it did not create.
        services.TryAddSingleton(database);
        services.TryAddSingleton<PermissionKitCosmosContext>();

        services.Replace(ServiceDescriptor.Scoped<IResourceStore, CosmosResourceStore>());
        services.Replace(ServiceDescriptor.Scoped<IRolePermissionStore, CosmosRolePermissionStore>());
        services.Replace(ServiceDescriptor.Scoped<IDefaultPermissionStore, CosmosDefaultPermissionStore>());
        services.Replace(ServiceDescriptor.Scoped<IPermissionKitUnitOfWork, CosmosPermissionKitUnitOfWork>());
        services.Replace(ServiceDescriptor.Scoped(
            typeof(IUserPermissionStore<>).MakeGenericType(builder.UserKeyType),
            typeof(CosmosUserPermissionStore<>).MakeGenericType(builder.UserKeyType)));

        if (options.EnsureContainersOnStartup)
            services.AddHostedService<CosmosContainerInitializer>();
        services.AddStoreCacheInvalidation(builder.UserKeyType); // direct store writes flush the policy cache
        return builder;
    }
}
