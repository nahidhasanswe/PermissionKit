using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;
using PermissionKit.AspNetCore;

namespace PermissionKit.AspNetCore.Tests;

/// <summary>Authenticates from headers: X-User (user id), X-Roles (comma separated), X-Perms (permission claims in the "token").</summary>
public sealed class HeaderAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "Header";

    public HeaderAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : base(options, logger, encoder) { }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-User", out var user)) return Task.FromResult(AuthenticateResult.NoResult());

        var claims = new List<Claim> { new("sub", user.ToString()) };
        if (Request.Headers.TryGetValue("X-Roles", out var roles))
            claims.AddRange(roles.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(r => new Claim(ClaimTypes.Role, r)));
        if (Request.Headers.TryGetValue("X-Perms", out var perms))
            claims.AddRange(perms.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => new Claim("permission", p)));

        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}

public sealed class TestApp : IAsyncDisposable
{
    private readonly WebApplication _app;
    public HttpClient Client { get; }

    private TestApp(WebApplication app)
    {
        _app = app;
        Client = app.GetTestClient();
    }

    /// <summary>
    /// Seeds: resources order{read.everyone, all, delete} and policy{manage}; default = order:read.everyone;
    /// role admin = policy:manage; user u1 = order:delete; user u3 = order:delete + role admin; user u5 = order:all.
    /// </summary>
    public static async Task<TestApp> StartAsync(
        bool middleware = true, bool transformation = false, string claimType = "permission", bool wildcards = false,
        bool trustTokenClaims = false, bool middlewareBeforeAuthentication = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        builder.Services.AddAuthentication(HeaderAuthHandler.SchemeName).AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>(HeaderAuthHandler.SchemeName, null);
        var kit = builder.Services.AddPermissionKit<string>(o =>
        {
            o.PermissionClaimType = claimType;
            o.ScopeWildcards.Enabled = wildcards;
            o.TrustTokenPermissionClaims = trustTokenClaims;
        });
        kit.AddInMemoryStores();
        var common = kit.AddAspNetCore();
        if (transformation) common.AddClaimsTransformation();

        var app = builder.Build();
        if (middleware && middlewareBeforeAuthentication) app.UsePermissionKit();   // misordered on purpose
        app.UseAuthentication();
        if (middleware && !middlewareBeforeAuthentication) app.UsePermissionKit();
        app.UseAuthorization();

        app.MapGet("/orders", () => "orders").RequireAuthorization(new HasPermissionAttribute("order:read.everyone", "order:all"));
        app.MapGet("/delete", () => "deleted").RequireAuthorization(new HasPermissionAttribute("order:delete"));
        app.MapGet("/admin", [HasPermission("policy:manage")] () => "admin");
        app.MapGet("/both", () => "both").RequireAuthorization(new HasPermissionAttribute("order:delete"), new HasPermissionAttribute("policy:manage"));
        app.MapGet("/open", () => "open");
        app.MapGet("/claims", (HttpContext http) =>
            http.User.FindAll(claimType).Select(c => c.Value).OrderBy(v => v).ToArray());

        await Seed(app.Services);
        await app.StartAsync();
        return new TestApp(app);
    }

    private static async Task Seed(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<IResourceManager>().SyncAsync(new[]
        {
            new PermissionResource("order", new[] { Permission.Parse("order:read.everyone"), Permission.Parse("order:all"), Permission.Parse("order:delete") }),
            new PermissionResource("policy", new[] { Permission.Parse("policy:manage") }),
        });
        await sp.GetRequiredService<IDefaultPermissionStore>().SetPermissionsAsync(new[] { Permission.Parse("order:read.everyone") });
        await sp.GetRequiredService<IRolePermissionManager>().SetAsync("admin", new[] { Permission.Parse("policy:manage") });
        var users = sp.GetRequiredService<IUserPermissionManager<string>>();
        await users.SetAsync("u1", new[] { Permission.Parse("order:delete") });
        await users.SetAsync("u3", new[] { Permission.Parse("order:delete") });
        await users.SetAsync("u5", new[] { Permission.Parse("order:all") });
    }

    public async Task<HttpResponseMessage> GetAsync(string path, string? user = null, string? roles = null, string? perms = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (user is not null) request.Headers.Add("X-User", user);
        if (roles is not null) request.Headers.Add("X-Roles", roles);
        if (perms is not null) request.Headers.Add("X-Perms", perms);
        return await Client.SendAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
    }
}
