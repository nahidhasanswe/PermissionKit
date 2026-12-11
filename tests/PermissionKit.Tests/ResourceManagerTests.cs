using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using PermissionKit.Abstractions;
using Xunit;
using static PermissionKit.Tests.TestKit;

namespace PermissionKit.Tests;

public class ResourceManagerTests
{
    private static IResourceManager Manager(out ServiceProvider sp)
    {
        sp = Build();
        return sp.GetRequiredService<IResourceManager>();
    }

    [Fact]
    public async Task Create_rejects_permission_of_another_resource()
    {
        var m = Manager(out _);
        var ex = await Assert.ThrowsAsync<PermissionValidationException>(
            () => m.CreateAsync(Resource("order", "order:read", "policy:manage")));
        Assert.Equal(new[] { P("policy:manage") }, ex.InvalidPermissions);
    }

    [Fact]
    public async Task Create_rejects_duplicate_permissions()
    {
        var m = Manager(out _);
        await Assert.ThrowsAsync<PermissionValidationException>(
            () => m.CreateAsync(Resource("order", "order:read", "ORDER:read")));
    }

    [Fact]
    public async Task Create_rejects_existing_and_update_rejects_missing()
    {
        var m = Manager(out _);
        await m.CreateAsync(Resource("order", "order:read"));
        await Assert.ThrowsAsync<PermissionValidationException>(() => m.CreateAsync(Resource("order", "order:read")));
        await Assert.ThrowsAsync<PermissionValidationException>(() => m.UpdateAsync(Resource("nope", "nope:read")));
    }

    [Fact]
    public async Task Update_replaces_permissions()
    {
        var m = Manager(out _);
        await m.CreateAsync(Resource("order", "order:read"));
        await m.UpdateAsync(Resource("order", "order:read", "order:write"));
        var found = await m.FindByNameAsync("order");
        Assert.Equal(2, found!.Permissions.Count);
    }

    [Fact]
    public async Task Sync_creates_updates_and_removes_stale()
    {
        var m = Manager(out _);
        await m.CreateAsync(Resource("order", "order:read"));
        await m.CreateAsync(Resource("stale", "stale:read"));

        await m.SyncAsync(new[]
        {
            Resource("order", "order:read", "order:write"),
            Resource("policy", "policy:manage"),
        });

        var all = await m.ListAsync(null, 0, 100);
        Assert.Equal(new[] { "order", "policy" }, all.Select(r => r.Name));
        Assert.Equal(2, all[0].Permissions.Count);
    }

    [Fact]
    public async Task Sync_rejects_duplicate_names_without_writing()
    {
        var m = Manager(out _);
        await Assert.ThrowsAsync<PermissionValidationException>(() => m.SyncAsync(new[]
        {
            Resource("order", "order:read"), Resource("ORDER", "ORDER:read"),
        }));
        Assert.Empty(await m.ListAsync(null, 0, 100));
    }

    [Fact]
    public async Task List_filters_by_search_and_pages()
    {
        var m = Manager(out _);
        foreach (var n in new[] { "alpha", "beta", "gamma" }) await m.CreateAsync(Resource(n, $"{n}:read"));
        Assert.Equal(new[] { "beta" }, (await m.ListAsync("bet", 0, 10)).Select(r => r.Name));
        Assert.Equal(new[] { "beta" }, (await m.ListAsync(null, 1, 1)).Select(r => r.Name));
    }
}
