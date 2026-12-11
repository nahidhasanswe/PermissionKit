using System;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PermissionKit;
using PermissionKit.Abstractions;
using PermissionKit.RavenDb;
using Raven.Client.Documents;

namespace Microsoft.Extensions.DependencyInjection;

public static class PermissionKitRavenBuilderExtensions
{
    /// <summary>
    /// Stores resources and grants in the database of the given document store and makes manager writes one RavenDB transaction.
    /// The store is owned by the host: PermissionKit never disposes it. Returns the non-generic builder, so call typed methods
    /// such as <c>AddDistributedCache()</c> before this one. Deploy the index once with
    /// <see cref="PermissionKitRavenInitializer.EnsureIndexesAsync"/> or set <see cref="PermissionKitRavenOptions.EnsureIndexesOnStartup"/>.
    /// </summary>
    public static IPermissionKitBuilder AddRavenDbStores(
        this IPermissionKitBuilder builder, IDocumentStore store, Action<PermissionKitRavenOptions>? configure = null) =>
        builder.AddRavenDbStores(_ => store, configure);

    public static IPermissionKitBuilder AddRavenDbStores(
        this IPermissionKitBuilder builder, Func<IServiceProvider, IDocumentStore> store, Action<PermissionKitRavenOptions>? configure = null)
    {
        var services = builder.Services;
        var options = new PermissionKitRavenOptions();
        configure?.Invoke(options);
        services.Configure<PermissionKitRavenOptions>(o =>
        {
            o.MaxPermissionsPerDocument = options.MaxPermissionsPerDocument;
            o.MaxConcurrencyRetries = options.MaxConcurrencyRetries;
            o.EnsureIndexesOnStartup = options.EnsureIndexesOnStartup;
        });

        // Not registered as IDocumentStore on purpose: the container would dispose a store it did not create (factory results are disposed).
        services.Replace(ServiceDescriptor.Singleton(sp => new RavenStoreHolder(store, sp)));
        services.TryAddScoped(sp => new RavenSessionAccessor(
            sp.GetRequiredService<RavenStoreHolder>(), sp.GetRequiredService<IOptions<PermissionKitRavenOptions>>().Value));

        services.Replace(ServiceDescriptor.Scoped<IResourceStore, RavenResourceStore>());
        services.Replace(ServiceDescriptor.Scoped<IRolePermissionStore, RavenRolePermissionStore>());
        services.Replace(ServiceDescriptor.Scoped<IDefaultPermissionStore, RavenDefaultPermissionStore>());
        services.Replace(ServiceDescriptor.Scoped<IPermissionKitUnitOfWork, RavenPermissionKitUnitOfWork>());
        services.Replace(ServiceDescriptor.Scoped(
            typeof(IUserPermissionStore<>).MakeGenericType(builder.UserKeyType),
            typeof(RavenUserPermissionStore<>).MakeGenericType(builder.UserKeyType)));

        if (options.EnsureIndexesOnStartup)
            services.AddHostedService<RavenIndexInitializer>();
        services.AddStoreCacheInvalidation(builder.UserKeyType); // direct store writes flush the policy cache
        return builder;
    }
}
