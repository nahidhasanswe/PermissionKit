using System.Linq;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PermissionKit;
using PermissionKit.Abstractions;
using PermissionKit.AspNetCore;

namespace Microsoft.Extensions.DependencyInjection
{
    public static class PermissionKitAspNetCoreServiceExtensions
    {
        /// <summary>
        /// Enables <c>[HasPermission]</c>: registers authorization, the dynamic policy provider (replacing the default
        /// one) and the authorization handler.
        /// </summary>
        public static IPermissionKitBuilder AddAspNetCore(this IPermissionKitBuilder builder)
        {
            var services = builder.Services;
            services.AddAuthorization();

            // Keep the host's own provider (if any) as the fallback for every policy that is not [HasPermission].
            var previous = DescriptorChain.Last(services, typeof(IAuthorizationPolicyProvider));
            var alreadyOurs = previous?.ImplementationFactory is not null && previous.ImplementationType is null
                && services.Any(d => d.ServiceType == typeof(PermissionPolicyProviderMarker));
            if (!alreadyOurs)
            {
                var hostProvider = previous is null || previous.ImplementationType == typeof(DefaultAuthorizationPolicyProvider)
                    ? null : previous;
                services.TryAddSingleton<PermissionPolicyProviderMarker>();
                services.Replace(ServiceDescriptor.Singleton<IAuthorizationPolicyProvider>(sp => new PermissionPolicyProvider(
                    sp.GetRequiredService<IOptions<AuthorizationOptions>>(),
                    hostProvider is null ? null : (IAuthorizationPolicyProvider)DescriptorChain.Create(sp, hostProvider))));
            }
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IAuthorizationHandler, PermissionAuthorizationHandler>());
            return builder;
        }

        /// <summary>Adds the permission claims during authentication instead of (or as well as) via the middleware.</summary>
        public static IPermissionKitBuilder AddClaimsTransformation(this IPermissionKitBuilder builder)
        {
            var services = builder.Services;
            if (services.Any(d => d.ServiceType == typeof(PermissionTransformationMarker))) return builder;
            services.AddSingleton<PermissionTransformationMarker>();

            // Run the host's own transformation first (ASP.NET Core's default no-op one is not worth chaining).
            var previous = DescriptorChain.Last(services, typeof(IClaimsTransformation));
            var hostTransformation = previous is null || previous.ImplementationType?.Name == "NoopClaimsTransformation"
                ? null : previous;
            services.Replace(ServiceDescriptor.Scoped<IClaimsTransformation>(sp => new PermissionClaimsTransformation(
                sp.GetRequiredService<IPrincipalPermissionEvaluator>(),
                sp.GetRequiredService<IOptions<PermissionKitOptions>>(),
                hostTransformation is null ? null : (IClaimsTransformation)DescriptorChain.Create(sp, hostTransformation))));
            return builder;
        }
    }
}

namespace Microsoft.AspNetCore.Builder
{
    public static class PermissionKitApplicationBuilderExtensions
    {
        /// <summary>Adds permission claims to the principal. Call after <c>UseAuthentication()</c>, before <c>UseAuthorization()</c>.</summary>
        public static IApplicationBuilder UsePermissionKit(this IApplicationBuilder app) =>
            app.UseMiddleware<PermissionKit.AspNetCore.PermissionKitMiddleware>();
    }
}

namespace PermissionKit.AspNetCore
{
    internal sealed class PermissionPolicyProviderMarker { }

    internal sealed class PermissionTransformationMarker { }
}
