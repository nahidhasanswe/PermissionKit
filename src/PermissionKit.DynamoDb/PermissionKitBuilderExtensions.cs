using System;
using Amazon.DynamoDBv2;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PermissionKit;
using PermissionKit.Abstractions;
using PermissionKit.DynamoDb;

namespace Microsoft.Extensions.DependencyInjection;

public static class PermissionKitDynamoDbBuilderExtensions
{
    /// <summary>
    /// Stores resources and grants in DynamoDB. Returns the non-generic builder, so call typed methods such as
    /// <c>AddDistributedCache()</c> before this one. DynamoDB has no migrations: call
    /// <see cref="PermissionKitDynamoDbInitializer.EnsureTablesAsync"/> once, or set
    /// <see cref="PermissionKitDynamoDbOptions.EnsureTablesOnStartup"/>. The client stays yours: the container never disposes it.
    /// </summary>
    public static IPermissionKitBuilder AddDynamoDbStores(
        this IPermissionKitBuilder builder, IAmazonDynamoDB client, Action<PermissionKitDynamoDbOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        var services = builder.Services;
        var options = new PermissionKitDynamoDbOptions();
        configure?.Invoke(options);
        services.Configure<PermissionKitDynamoDbOptions>(o =>
        {
            o.TablePrefix = options.TablePrefix;
            o.ResourcesTable = options.ResourcesTable;
            o.RolePermissionsTable = options.RolePermissionsTable;
            o.UserPermissionsTable = options.UserPermissionsTable;
            o.DefaultPermissionsTable = options.DefaultPermissionsTable;
            o.MaxPermissionsPerItem = options.MaxPermissionsPerItem;
            o.EnsureTablesOnStartup = options.EnsureTablesOnStartup;
        });

        // Not registered as IAmazonDynamoDB on purpose: the container would dispose a client it did not create.
        services.TryAddSingleton(sp => new DynamoTables(client, sp.GetRequiredService<IOptions<PermissionKitDynamoDbOptions>>()));

        services.Replace(ServiceDescriptor.Scoped<IResourceStore, DynamoResourceStore>());
        services.Replace(ServiceDescriptor.Scoped<IRolePermissionStore, DynamoRolePermissionStore>());
        services.Replace(ServiceDescriptor.Scoped<IDefaultPermissionStore, DynamoDefaultPermissionStore>());
        services.Replace(ServiceDescriptor.Scoped<IPermissionKitUnitOfWork, DynamoPermissionKitUnitOfWork>());
        services.Replace(ServiceDescriptor.Scoped(
            typeof(IUserPermissionStore<>).MakeGenericType(builder.UserKeyType),
            typeof(DynamoUserPermissionStore<>).MakeGenericType(builder.UserKeyType)));

        if (options.EnsureTablesOnStartup)
            services.AddHostedService<DynamoTableInitializer>();
        services.AddStoreCacheInvalidation(builder.UserKeyType); // direct store writes flush the policy cache
        return builder;
    }
}
