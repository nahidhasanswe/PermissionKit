using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;
using Xunit;
using static PermissionKit.Tests.TestKit;

namespace PermissionKit.Tests;

public class ManagerValidationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Blank_role_keys_are_rejected(string? roleKey)
    {
        var sp = Build();
        var roles = sp.GetRequiredService<IRolePermissionManager>();
        await Assert.ThrowsAsync<PermissionValidationException>(() => roles.SetAsync(roleKey!, Array.Empty<Permission>()));
        await Assert.ThrowsAsync<PermissionValidationException>(() => roles.RemoveRoleAsync(roleKey!));
        await Assert.ThrowsAsync<PermissionValidationException>(() => roles.GetAsync(roleKey!));
    }

    [Fact]
    public async Task Null_permission_lists_and_entries_are_rejected_cleanly()
    {
        var sp = Build();
        await SeedAsync(sp);
        var roles = sp.GetRequiredService<IRolePermissionManager>();
        var users = sp.GetRequiredService<IUserPermissionManager<string>>();
        var defaults = sp.GetRequiredService<IDefaultPermissionManager>();

        await Assert.ThrowsAsync<ArgumentNullException>(() => roles.SetAsync("admin", null!));
        await Assert.ThrowsAsync<PermissionValidationException>(() => roles.SetAsync("admin", new Permission[] { null! }));
        await Assert.ThrowsAsync<PermissionValidationException>(() => users.SetAsync("u1", new Permission[] { null! }));
        await Assert.ThrowsAsync<PermissionValidationException>(() => defaults.SetAsync(new Permission[] { null! }));
    }

    [Theory]
    [InlineData("bad:name")]
    [InlineData("bad name")]
    [InlineData("")]
    public async Task Resource_names_must_be_valid(string name)
    {
        var sp = Build();
        var resources = sp.GetRequiredService<IResourceManager>();
        await Assert.ThrowsAsync<PermissionValidationException>(() => resources.CreateAsync(new PermissionResource(name, new List<Permission>())));
    }

    [Fact]
    public async Task Resources_with_missing_permission_lists_are_rejected()
    {
        var sp = Build();
        var resources = sp.GetRequiredService<IResourceManager>();
        await Assert.ThrowsAsync<PermissionValidationException>(() => resources.CreateAsync(new PermissionResource("order", null!)));
        await Assert.ThrowsAsync<PermissionValidationException>(() => resources.SyncAsync(new PermissionResource[] { null! }));
    }

    [Fact]
    public async Task The_in_memory_store_keeps_its_own_copy_of_the_callers_list()
    {
        var sp = Build();
        var resources = sp.GetRequiredService<IResourceManager>();
        var list = new List<Permission> { P("order:read") };

        await resources.CreateAsync(new PermissionResource("order", list));
        list.Add(P("order:write"));

        Assert.Single((await resources.FindByNameAsync("order"))!.Permissions);
    }

    [Fact]
    public async Task Default_permission_manager_validates_stores_and_invalidates()
    {
        var spy = new SpyCache();
        var sp = Build(services: s => s.AddSingleton<IPolicyCache<string>>(spy));
        await SeedAsync(sp);
        spy.Calls.Clear();
        var defaults = sp.GetRequiredService<IDefaultPermissionManager>();

        await Assert.ThrowsAsync<PermissionValidationException>(() => defaults.SetAsync(new[] { P("ghost:fly") }));
        Assert.Empty(spy.Calls);

        await defaults.SetAsync(new[] { P("order:read.everyone"), P("ORDER:READ.EVERYONE") });
        Assert.Equal(new[] { P("order:read.everyone") }, await defaults.GetAsync());
        Assert.Equal(new[] { "all" }, spy.Calls);

        await defaults.SetAsync(new[] { P("order:read.everyone") });   // unchanged: no write, no invalidation
        Assert.Equal(new[] { "all" }, spy.Calls);
    }

    [Fact]
    public async Task Resource_changes_invalidate_cached_policies_but_no_ops_do_not()
    {
        var spy = new SpyCache();
        var sp = Build(services: s => s.AddSingleton<IPolicyCache<string>>(spy));
        var resources = sp.GetRequiredService<IResourceManager>();

        await resources.CreateAsync(Resource("order", "order:read"));
        await resources.UpdateAsync(Resource("order", "order:read", "order:write"));
        await resources.SyncAsync(new[] { Resource("order", "order:read", "order:write"), Resource("policy", "policy:manage") });
        await resources.DeleteAsync("policy");
        Assert.Equal(new[] { "all", "all", "all", "all" }, spy.Calls);

        spy.Calls.Clear();
        await resources.SyncAsync(new[] { Resource("order", "order:read", "order:write") });   // nothing to change
        await resources.DeleteAsync("missing");
        Assert.Empty(spy.Calls);
    }

    [Fact]
    public async Task A_removed_permission_stops_being_granted_through_a_wildcard_straight_away()
    {
        var sp = Build(options: o => o.ScopeWildcards.Enabled = true);
        var resources = sp.GetRequiredService<IResourceManager>();
        await resources.CreateAsync(Resource("order", "order:all", "order:read", "order:delete"));
        await sp.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u1", new[] { P("order:all") });
        var evaluator = sp.GetRequiredService<IPolicyEvaluator<string>>();
        Assert.True((await evaluator.EvaluateAsync(Principal("u1"))).HasPermission(P("order:delete")));

        await resources.UpdateAsync(Resource("order", "order:all", "order:read"));

        Assert.False((await evaluator.EvaluateAsync(Principal("u1"))).HasPermission(P("order:delete")));
    }

    [Fact]
    public void A_second_user_key_type_is_refused()
    {
        var services = new ServiceCollection();
        services.AddPermissionKit<string>();
        services.AddPermissionKit<string>();   // same type again is fine
        Assert.Throws<InvalidOperationException>(() => services.AddPermissionKit<Guid>());
    }

    [Fact]
    public void Distributed_cache_requires_an_IDistributedCache_at_startup()
    {
        var without = new ServiceCollection();
        without.AddPermissionKit<string>().AddInMemoryStores().AddDistributedCache();
        using var spWithout = without.BuildServiceProvider();
        Assert.Contains(typeof(IDistributedCache),
            PermissionKitStartupValidator<string>.FindMissing(spWithout.GetRequiredService<IServiceProviderIsService>()));

        var with = new ServiceCollection();
        with.AddPermissionKit<string>().AddInMemoryStores().AddDistributedCache();
        with.AddDistributedMemoryCache();
        using var spWith = with.BuildServiceProvider();
        Assert.Empty(PermissionKitStartupValidator<string>.FindMissing(spWith.GetRequiredService<IServiceProviderIsService>()));
    }

    [Fact]
    public async Task The_startup_validator_runs_as_a_hosted_service()
    {
        var services = new ServiceCollection();
        services.AddPermissionKit<string>();   // no stores
        using var sp = services.BuildServiceProvider();
        var hosted = sp.GetServices<Microsoft.Extensions.Hosting.IHostedService>().Single();
        await Assert.ThrowsAsync<InvalidOperationException>(() => hosted.StartAsync(default));
    }

    [Theory]
    [InlineData("16", true)]
    [InlineData("0x10", false)]
    [InlineData(" 16", false)]
    [InlineData("+16", false)]
    [InlineData("016", false)]
    public void Numeric_user_keys_must_use_their_canonical_text(string sub, bool accepted)
    {
        var accessor = new ClaimsUserKeyAccessor<int>(Options.Create(new PermissionKitOptions()));
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            new[] { new System.Security.Claims.Claim("sub", sub) }, "test"));

        Assert.Equal(accepted, accessor.TryGetUserKey(principal, out var id));
        if (accepted) Assert.Equal(16, id);
    }

    [Fact]
    public void Guid_user_keys_accept_either_letter_case()
    {
        var guid = Guid.NewGuid();
        var accessor = new ClaimsUserKeyAccessor<Guid>(Options.Create(new PermissionKitOptions()));
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            new[] { new System.Security.Claims.Claim("sub", guid.ToString().ToUpperInvariant()) }, "test"));
        Assert.True(accessor.TryGetUserKey(principal, out var id));
        Assert.Equal(guid, id);
    }
}
