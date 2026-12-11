using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;
using Xunit;

namespace PermissionKit.AspNetCore.Tests;

/// <summary>The host's own claims transformation and authorization policy provider must keep working next to PermissionKit's.</summary>
public class ChainingTests
{
    private sealed class TenantTransformation : IClaimsTransformation
    {
        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            if (!principal.HasClaim(c => c.Type == "tenant")) ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim("tenant", "acme"));
            return Task.FromResult(principal);
        }
    }

    private sealed class HostPolicyProvider : IAuthorizationPolicyProvider
    {
        private readonly DefaultAuthorizationPolicyProvider _default;
        public HostPolicyProvider(IOptions<AuthorizationOptions> options) => _default = new DefaultAuthorizationPolicyProvider(options);

        public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName) =>
            policyName == "tenant-acme"
                ? Task.FromResult<AuthorizationPolicy?>(new AuthorizationPolicyBuilder().RequireClaim("tenant", "acme").Build())
                : _default.GetPolicyAsync(policyName);

        public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => _default.GetDefaultPolicyAsync();
        public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => _default.GetFallbackPolicyAsync();
    }

    private static async Task<(WebApplication App, HttpClient Client)> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication(HeaderAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>(HeaderAuthHandler.SchemeName, null);

        // The host registers its own pieces first ...
        builder.Services.AddSingleton<IClaimsTransformation, TenantTransformation>();
        builder.Services.AddSingleton<IAuthorizationPolicyProvider, HostPolicyProvider>();

        // ... then adds PermissionKit.
        builder.Services.AddPermissionKit<string>().AddInMemoryStores().AddAspNetCore().AddClaimsTransformation();

        var app = builder.Build();
        app.UseAuthentication();
        app.UsePermissionKit();
        app.UseAuthorization();
        app.MapGet("/tenant", () => "tenant").RequireAuthorization("tenant-acme");
        app.MapGet("/read", [HasPermission("order:read")] () => "read");
        app.MapGet("/tenants", (ClaimsPrincipal user) => user.FindAll("tenant").Select(c => c.Value).ToArray());

        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IResourceManager>()
                .CreateAsync(new PermissionResource("order", new[] { Permission.Parse("order:read") }));
            await scope.ServiceProvider.GetRequiredService<IUserPermissionManager<string>>()
                .SetAsync("u1", new[] { Permission.Parse("order:read") });
        }
        await app.StartAsync();
        return (app, app.GetTestClient());
    }

    private static HttpRequestMessage Get(string path, string user)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-User", user);
        return request;
    }

    [Fact]
    public async Task The_hosts_policy_provider_and_PermissionKit_policies_both_work()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;

        // The host's own policy ("tenant-acme") still resolves through its provider ...
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Get("/tenant", "u1"))).StatusCode);
        // ... and [HasPermission] still resolves through PermissionKit's.
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Get("/read", "u1"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Get("/read", "u2"))).StatusCode);
    }

    [Fact]
    public async Task The_hosts_claims_transformation_still_runs()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;

        var tenants = await (await client.SendAsync(Get("/tenants", "u1"))).Content.ReadFromJsonAsync<string[]>();
        Assert.Equal(new[] { "acme" }, tenants);
    }

    [Fact]
    public async Task Registering_the_pieces_twice_does_not_chain_PermissionKit_to_itself()
    {
        var services = new ServiceCollection();
        services.AddAuthentication();
        var kit = services.AddPermissionKit<string>().AddInMemoryStores();
        kit.AddAspNetCore().AddAspNetCore().AddClaimsTransformation().AddClaimsTransformation();
        using var sp = services.BuildServiceProvider();

        var provider = sp.GetRequiredService<IAuthorizationPolicyProvider>();
        Assert.NotNull(await provider.GetPolicyAsync("perm:order:read"));
        Assert.Null(await provider.GetPolicyAsync("unknown"));   // would recurse forever if it had chained to itself
        using var scope = sp.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IClaimsTransformation>());
    }
}
