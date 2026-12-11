using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using PermissionKit.Abstractions;
using Xunit;
using static PermissionKit.Tests.TestKit;

namespace PermissionKit.Tests;

public class PermissionManagerTests
{
    private static async Task<(ServiceProvider sp, SpyCache spy)> Setup()
    {
        var spy = new SpyCache();
        var sp = Build(services: s => s.AddSingleton<IPolicyCache<string>>(spy));
        await SeedAsync(sp);
        spy.Calls.Clear();                         // seeding resources invalidates too; the tests count only their own calls
        spy.InvalidatedWithCancelledToken.Clear();
        return (sp, spy);
    }

    [Fact]
    public async Task Role_set_rejects_unknown_permissions()
    {
        var (sp, spy) = await Setup();
        var roles = sp.GetRequiredService<IRolePermissionManager>();

        var ex = await Assert.ThrowsAsync<PermissionValidationException>(
            () => roles.SetAsync("admin", new[] { P("order:all"), P("ghost:fly") }));

        Assert.Equal(new[] { P("ghost:fly") }, ex.InvalidPermissions);
        Assert.Empty(await roles.GetAsync("admin"));
        Assert.Empty(spy.Calls);
    }

    [Fact]
    public async Task Role_set_stores_deduplicated_and_invalidates_everything()
    {
        var (sp, spy) = await Setup();
        var roles = sp.GetRequiredService<IRolePermissionManager>();

        await roles.SetAsync("admin", new[] { P("order:all"), P("ORDER:ALL"), P("policy:manage") });

        Assert.Equal(2, (await roles.GetAsync("admin")).Count);
        Assert.Equal(new[] { "all" }, spy.Calls);
    }

    [Fact]
    public async Task Role_set_with_unchanged_permissions_is_a_no_op()
    {
        var (sp, spy) = await Setup();
        var roles = sp.GetRequiredService<IRolePermissionManager>();
        await roles.SetAsync("admin", new[] { P("order:all") });
        spy.Calls.Clear();

        await roles.SetAsync("admin", new[] { P("order:all") });
        Assert.Empty(spy.Calls);
    }

    [Fact]
    public async Task Role_set_empty_clears_and_role_remove_invalidates()
    {
        var (sp, spy) = await Setup();
        var roles = sp.GetRequiredService<IRolePermissionManager>();
        await roles.SetAsync("admin", new[] { P("order:all") });

        await roles.SetAsync("admin", System.Array.Empty<Permission>());
        Assert.Empty(await roles.GetAsync("admin"));

        await roles.RemoveRoleAsync("admin");
        Assert.Equal(new[] { "all", "all", "all" }, spy.Calls);
    }

    [Fact]
    public async Task User_set_validates_and_invalidates_only_that_user()
    {
        var (sp, spy) = await Setup();
        var users = sp.GetRequiredService<IUserPermissionManager<string>>();

        await Assert.ThrowsAsync<PermissionValidationException>(() => users.SetAsync("u1", new[] { P("ghost:fly") }));
        Assert.Empty(spy.Calls);

        await users.SetAsync("u1", new[] { P("order:delete") });
        Assert.Equal(new[] { P("order:delete") }, await users.GetAsync("u1"));
        Assert.Equal(new[] { "user:u1" }, spy.Calls);

        await users.RemoveAsync("u1");
        Assert.Empty(await users.GetAsync("u1"));
        Assert.Equal(new[] { "user:u1", "user:u1" }, spy.Calls);
    }

    [Fact]
    public async Task Invalidation_is_not_cancelled_with_the_request()
    {
        var (sp, spy) = await Setup();
        using var cts = new System.Threading.CancellationTokenSource();

        await sp.GetRequiredService<IRolePermissionManager>().SetAsync("admin", new[] { P("order:all") }, cts.Token);
        await sp.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u1", new[] { P("order:all") }, cts.Token);
        cts.Cancel();

        Assert.Equal(2, spy.InvalidatedWithCancelledToken.Count);
        Assert.All(spy.InvalidatedWithCancelledToken, usedCancellableToken => Assert.False(usedCancellableToken));
    }
}
