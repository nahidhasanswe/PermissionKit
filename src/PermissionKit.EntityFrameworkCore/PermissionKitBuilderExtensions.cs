using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PermissionKit;
using PermissionKit.Abstractions;
using PermissionKit.EntityFrameworkCore;

namespace Microsoft.Extensions.DependencyInjection;

public static class PermissionKitEntityFrameworkBuilderExtensions
{
    /// <summary>
    /// Stores resources and grants through <typeparamref name="TContext"/>, which must include PermissionKit's model
    /// (<c>ApplyPermissionKitConfiguration</c>, or use <see cref="PermissionKitDbContext{TUserKey}"/>), and makes
    /// manager writes transactional. Returns the non-generic builder, so call typed methods such as
    /// <c>AddDistributedCache()</c> before this one. <paramref name="configureWrites"/> tunes the retry of conflicting writes.
    /// </summary>
    public static IPermissionKitBuilder AddEntityFrameworkStores<TContext>(
        this IPermissionKitBuilder builder, Action<PermissionKitEfWriteOptions>? configureWrites = null)
        where TContext : DbContext
    {
        var services = builder.Services;
        var writeOptions = services.AddOptions<PermissionKitEfWriteOptions>();
        if (configureWrites is not null) writeOptions.Configure(configureWrites);
        services.Replace(ServiceDescriptor.Scoped<IResourceStore, EfResourceStore<TContext>>());
        services.Replace(ServiceDescriptor.Scoped<IRolePermissionStore, EfRolePermissionStore<TContext>>());
        services.Replace(ServiceDescriptor.Scoped<IDefaultPermissionStore, EfDefaultPermissionStore<TContext>>());
        services.Replace(ServiceDescriptor.Scoped<IPermissionKitUnitOfWork, EfPermissionKitUnitOfWork<TContext>>());
        services.Replace(ServiceDescriptor.Scoped(
            typeof(IUserPermissionStore<>).MakeGenericType(builder.UserKeyType),
            typeof(EfUserPermissionStore<,>).MakeGenericType(typeof(TContext), builder.UserKeyType)));
        services.AddStoreCacheInvalidation(builder.UserKeyType); // direct store writes flush the policy cache
        return builder;
    }
}
