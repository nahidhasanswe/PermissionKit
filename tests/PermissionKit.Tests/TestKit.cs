using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using PermissionKit.Abstractions;

namespace PermissionKit.Tests;

internal static class TestKit
{
    public static ServiceProvider Build(
        Action<PermissionKitBuilder<string>>? configure = null, Action<IServiceCollection>? services = null,
        Action<PermissionKitOptions>? options = null)
    {
        var sc = new ServiceCollection();
        var builder = sc.AddPermissionKit<string>(options);
        builder.AddInMemoryStores();
        configure?.Invoke(builder);
        services?.Invoke(sc);
        return sc.BuildServiceProvider();
    }

    public static Permission P(string value) => Permission.Parse(value);

    public static PermissionResource Resource(string name, params string[] permissions) =>
        new(name, permissions.Select(Permission.Parse).ToList());

    /// <summary>Seeds order:{read.everyone,all,delete} and policy:manage.</summary>
    public static async Task SeedAsync(IServiceProvider sp)
    {
        var resources = sp.GetRequiredService<IResourceManager>();
        await resources.CreateAsync(Resource("order", "order:read.everyone", "order:all", "order:delete"));
        await resources.CreateAsync(Resource("policy", "policy:manage"));
    }

    public static ClaimsPrincipal Principal(string? userId, params string[] roles)
    {
        var claims = new List<Claim>();
        if (userId is not null) claims.Add(new Claim("sub", userId));
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, userId is null ? null : "test"));
    }
}

internal sealed class SpyCache : IPolicyCache<string>
{
    public List<string> Calls { get; } = new();
    /// <summary>For every invalidation: whether its cancellation token was already cancelled.</summary>
    public List<bool> InvalidatedWithCancelledToken { get; } = new();
    public Task<string> GetVersionAsync(string userId, CancellationToken ct = default) => Task.FromResult("0");
    public Task<PolicyResult<string>?> GetAsync(string userId, string version, CancellationToken ct = default) => Task.FromResult<PolicyResult<string>?>(null);
    public Task SetAsync(string userId, PolicyResult<string> policy, string version, CancellationToken ct = default) => Task.CompletedTask;
    public Task InvalidateUserAsync(string userId, CancellationToken ct = default) { Calls.Add($"user:{userId}"); InvalidatedWithCancelledToken.Add(ct.IsCancellationRequested || ct.CanBeCanceled); return Task.CompletedTask; }
    public Task InvalidateAllAsync(CancellationToken ct = default) { Calls.Add("all"); InvalidatedWithCancelledToken.Add(ct.IsCancellationRequested || ct.CanBeCanceled); return Task.CompletedTask; }
}
