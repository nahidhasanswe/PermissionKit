using System;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using PermissionKit;
using PermissionKit.Abstractions;
using PermissionKit.MongoDb;

namespace Microsoft.Extensions.DependencyInjection;

public static class PermissionKitMongoBuilderExtensions
{
    /// <summary>
    /// Stores resources and grants in the given database and makes manager writes transactional where the server allows.
    /// Returns the non-generic builder, so call typed methods such as <c>AddDistributedCache()</c> before this one.
    /// MongoDB has no migrations: call <see cref="PermissionKitMongoInitializer.EnsureIndexesAsync"/> once, or set
    /// <see cref="PermissionKitMongoOptions.EnsureIndexesOnStartup"/>.
    /// </summary>
    public static IPermissionKitBuilder AddMongoStores(
        this IPermissionKitBuilder builder, IMongoDatabase database, Action<PermissionKitMongoOptions>? configure = null) =>
        builder.AddMongoStores(_ => database, configure);

    public static IPermissionKitBuilder AddMongoStores(
        this IPermissionKitBuilder builder, Func<IServiceProvider, IMongoDatabase> database, Action<PermissionKitMongoOptions>? configure = null)
    {
        var services = builder.Services;
        var options = new PermissionKitMongoOptions();
        configure?.Invoke(options);
        services.Configure<PermissionKitMongoOptions>(o =>
        {
            o.ResourcesCollection = options.ResourcesCollection;
            o.RolePermissionsCollection = options.RolePermissionsCollection;
            o.UserPermissionsCollection = options.UserPermissionsCollection;
            o.DefaultPermissionsCollection = options.DefaultPermissionsCollection;
            o.MaxPermissionsPerDocument = options.MaxPermissionsPerDocument;
            o.EnsureIndexesOnStartup = options.EnsureIndexesOnStartup;
        });

        services.TryAddSingleton(database);
        // Not registered as IMongoClient on purpose: the container would dispose a client it did not create.
        services.TryAddSingleton(sp => new MongoTransactionSupport(sp.GetRequiredService<IMongoDatabase>().Client));
        services.TryAddSingleton<MongoCollections>();
        services.TryAddScoped<MongoSessionAccessor>();

        services.Replace(ServiceDescriptor.Scoped<IResourceStore, MongoResourceStore>());
        services.Replace(ServiceDescriptor.Scoped<IRolePermissionStore, MongoRolePermissionStore>());
        services.Replace(ServiceDescriptor.Scoped<IDefaultPermissionStore, MongoDefaultPermissionStore>());
        services.Replace(ServiceDescriptor.Scoped<IPermissionKitUnitOfWork, MongoPermissionKitUnitOfWork>());
        services.Replace(ServiceDescriptor.Scoped(
            typeof(IUserPermissionStore<>).MakeGenericType(builder.UserKeyType),
            typeof(MongoUserPermissionStore<>).MakeGenericType(builder.UserKeyType)));

        if (options.EnsureIndexesOnStartup)
            services.AddHostedService<MongoIndexInitializer>();
        services.AddStoreCacheInvalidation(builder.UserKeyType); // direct store writes flush the policy cache
        return builder;
    }
}
