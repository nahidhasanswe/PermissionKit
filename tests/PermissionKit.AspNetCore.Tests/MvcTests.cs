using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;
using Xunit;

namespace PermissionKit.AspNetCore.Tests;

[ApiController, Route("mvc/orders")]
[HasPermission("order:read.everyone", "order:all")]            // class level: any of these
public sealed class OrdersController : ControllerBase
{
    [HttpGet] public string List() => "orders";

    [HttpDelete("{id}")]
    [HasPermission("order:delete")]                             // class AND action: both must pass
    public string Delete(int id) => "deleted";

    [HttpGet("admin")]
    [HasPermission("order:delete")]
    [HasPermission("policy:manage")]                            // several attributes: all of them
    public string Admin() => "admin";

    [HttpGet("public"), AllowAnonymous]
    public string Public() => "public";

    [HttpGet("me")]
    public string[] Me() => User.FindAll("permission").Select(c => c.Value).OrderBy(v => v).ToArray();

    [HttpGet("other"), HasPermission("order:delete", AuthenticationSchemes = "Other")]
    public string OtherScheme() => "other";
}

/// <summary>A second authentication scheme (header X-Other) that PermissionKit's middleware does not see by default.</summary>
public sealed class OtherAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public OtherAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : base(options, logger, encoder) { }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
        Task.FromResult(Request.Headers.TryGetValue("X-Other", out var user)
            ? AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", user.ToString()) }, "Other")), "Other"))
            : AuthenticateResult.NoResult());
}

public class MvcTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication(HeaderAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>(HeaderAuthHandler.SchemeName, null)
            .AddScheme<AuthenticationSchemeOptions, OtherAuthHandler>("Other", null);
        builder.Services.AddControllers().AddApplicationPart(typeof(OrdersController).Assembly);
        builder.Services.AddPermissionKit<string>().AddInMemoryStores().AddAspNetCore();

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UsePermissionKit();
        _app.UseAuthorization();
        _app.MapControllers();

        using (var scope = _app.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            await sp.GetRequiredService<IResourceManager>().SyncAsync(new[]
            {
                new PermissionResource("order", new[] { Permission.Parse("order:read.everyone"), Permission.Parse("order:all"), Permission.Parse("order:delete") }),
                new PermissionResource("policy", new[] { Permission.Parse("policy:manage") }),
            });
            await sp.GetRequiredService<IDefaultPermissionManager>().SetAsync(new[] { Permission.Parse("order:read.everyone") });
            await sp.GetRequiredService<IRolePermissionManager>().SetAsync("admin", new[] { Permission.Parse("policy:manage") });
            await sp.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u1", new[] { Permission.Parse("order:delete") });
            await sp.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u3", new[] { Permission.Parse("order:delete") });
        }
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    private async Task<HttpStatusCode> Send(HttpMethod method, string path, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(method, path);
        foreach (var (name, value) in headers) request.Headers.Add(name, value);
        using var response = await _client.SendAsync(request);
        return response.StatusCode;
    }

    private Task<HttpStatusCode> Get(string path, params (string, string)[] headers) => Send(HttpMethod.Get, path, headers);

    [Fact]
    public async Task A_class_level_attribute_protects_every_action_and_defaults_apply_to_anonymous_callers()
    {
        Assert.Equal(HttpStatusCode.OK, await Get("/mvc/orders"));   // order:read.everyone is a default permission
        Assert.Equal(HttpStatusCode.OK, await Get("/mvc/orders", ("X-User", "nobody")));
    }

    [Fact]
    public async Task Class_and_action_attributes_must_both_pass()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await Send(HttpMethod.Delete, "/mvc/orders/1"));                  // not signed in
        Assert.Equal(HttpStatusCode.Forbidden, await Send(HttpMethod.Delete, "/mvc/orders/1", ("X-User", "nobody")));
        Assert.Equal(HttpStatusCode.OK, await Send(HttpMethod.Delete, "/mvc/orders/1", ("X-User", "u1")));
    }

    [Fact]
    public async Task Several_attributes_on_an_action_require_all_of_them()
    {
        Assert.Equal(HttpStatusCode.Forbidden, await Get("/mvc/orders/admin", ("X-User", "u1")));                     // delete only
        Assert.Equal(HttpStatusCode.OK, await Get("/mvc/orders/admin", ("X-User", "u3"), ("X-Roles", "admin")));      // delete + admin role
    }

    [Fact]
    public async Task AllowAnonymous_overrides_the_class_level_requirement()
    {
        Assert.Equal(HttpStatusCode.OK, await Get("/mvc/orders/public"));
    }

    [Fact]
    public async Task Token_permission_claims_do_not_open_controller_actions()
    {
        Assert.Equal(HttpStatusCode.Forbidden,
            await Send(HttpMethod.Delete, "/mvc/orders/1", ("X-User", "nobody"), ("X-Perms", "order:delete")));
    }

    [Fact]
    public async Task Controllers_see_the_evaluated_claims()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/mvc/orders/me");
        request.Headers.Add("X-User", "u1");
        using var response = await _client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("order:delete", body);
        Assert.Contains("order:read.everyone", body);
    }

    [Fact]
    public async Task An_action_on_a_different_authentication_scheme_is_evaluated_for_that_schemes_user()
    {
        // The middleware only evaluates the default scheme's user; the handler must evaluate the user this endpoint authenticated.
        Assert.Equal(HttpStatusCode.OK, await Get("/mvc/orders/other", ("X-Other", "u1")));
        Assert.Equal(HttpStatusCode.Forbidden, await Get("/mvc/orders/other", ("X-Other", "nobody")));
        // The default scheme's user does not count for an endpoint that demands the other scheme.
        Assert.NotEqual(HttpStatusCode.OK, await Get("/mvc/orders/other", ("X-User", "u1")));
    }
}
