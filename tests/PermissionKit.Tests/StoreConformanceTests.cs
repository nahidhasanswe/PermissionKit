using System;
using System.Linq;
using System.Threading.Tasks;
using PermissionKit.Abstractions;
using Xunit;

namespace PermissionKit.Tests;

/// <summary>
/// The behaviour every store implementation must have. Subclass it, supply fresh empty stores, and run it against your own
/// store. Stores assume the managers validated input, so grants are only made for permissions of existing resources.
/// </summary>
public abstract class StoreConformanceTests
{
    protected abstract IResourceStore Resources { get; }
    protected abstract IRolePermissionStore Roles { get; }
    protected abstract IUserPermissionStore<string> Users { get; }
    protected abstract IDefaultPermissionStore Defaults { get; }
    protected abstract IPermissionKitUnitOfWork UnitOfWork { get; }

    private static Permission P(string v) => Permission.Parse(v);
    private static PermissionResource R(string name, params string[] permissions) => new(name, permissions.Select(P).ToList());

    protected async Task SeedAsync()
    {
        await Resources.CreateAsync(R("order", "order:read.everyone", "order:all", "order:delete"));
        await Resources.CreateAsync(R("policy", "policy:manage"));
    }

    // ---- resources ----

    [Fact]
    public async Task Resource_create_then_find_is_case_insensitive()
    {
        await Resources.CreateAsync(R("Order", "Order:read", "Order:read.everyone"));

        var found = await Resources.FindByNameAsync("ORDER");

        Assert.NotNull(found);
        Assert.Equal("Order", found!.Name);
        Assert.Equal(2, found.Permissions.Count);
        Assert.Contains(P("order:read.everyone"), found.Permissions);
        Assert.Null(await Resources.FindByNameAsync("missing"));
    }

    [Fact]
    public async Task Resource_list_orders_by_name_filters_and_pages()
    {
        foreach (var n in new[] { "gamma", "alpha", "beta" }) await Resources.CreateAsync(R(n, $"{n}:read"));

        Assert.Equal(new[] { "alpha", "beta", "gamma" }, (await Resources.ListAsync(null, 0, 10)).Select(r => r.Name));
        Assert.Equal(new[] { "beta" }, (await Resources.ListAsync("ET", 0, 10)).Select(r => r.Name));
        Assert.Equal(new[] { "beta", "gamma" }, (await Resources.ListAsync(null, 1, 10)).Select(r => r.Name));
        Assert.Equal(new[] { "alpha" }, (await Resources.ListAsync(null, 0, 1)).Select(r => r.Name));
        Assert.Equal(3, (await Resources.ListAsync(null, 0, int.MaxValue)).Count);
    }

    [Fact]
    public async Task Resource_update_replaces_permissions()
    {
        await Resources.CreateAsync(R("order", "order:read", "order:write"));

        await Resources.UpdateAsync(R("order", "order:write", "order:delete"));

        var found = await Resources.FindByNameAsync("order");
        Assert.Equal(2, found!.Permissions.Count);
        Assert.Contains(P("order:delete"), found.Permissions);
        Assert.DoesNotContain(P("order:read"), found.Permissions);
    }

    [Fact]
    public async Task Resource_update_of_missing_resource_throws() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => Resources.UpdateAsync(R("nope", "nope:read")));

    [Fact]
    public async Task Resource_delete_removes_it_and_ignores_missing()
    {
        await Resources.CreateAsync(R("order", "order:read"));

        await Resources.DeleteAsync("ORDER");
        await Resources.DeleteAsync("order");

        Assert.Null(await Resources.FindByNameAsync("order"));
        Assert.Empty(await Resources.FindPermissionsAsync(new[] { P("order:read") }));
    }

    [Fact]
    public async Task Resource_find_permissions_returns_only_existing_ones()
    {
        await SeedAsync();

        var found = await Resources.FindPermissionsAsync(
            new[] { P("ORDER:ALL"), P("order:read.everyone"), P("order:read"), P("ghost:fly"), P("order:all") });

        Assert.Equal(2, found.Count);
        Assert.Contains(P("order:all"), found);
        Assert.Contains(P("order:read.everyone"), found);
        Assert.Empty(await Resources.FindPermissionsAsync(Array.Empty<Permission>()));
    }

    // ---- roles ----

    [Fact]
    public async Task Role_set_get_and_replace()
    {
        await SeedAsync();

        await Roles.SetPermissionsAsync("admin", new[] { P("order:all"), P("policy:manage") });
        Assert.Equal(2, (await Roles.GetPermissionsAsync("admin")).Count);

        await Roles.SetPermissionsAsync("admin", new[] { P("policy:manage"), P("order:delete") });
        var now = await Roles.GetPermissionsAsync("admin");
        Assert.Equal(2, now.Count);
        Assert.Contains(P("order:delete"), now);
        Assert.DoesNotContain(P("order:all"), now);
    }

    [Fact]
    public async Task Role_set_empty_clears_and_unknown_role_is_empty()
    {
        await SeedAsync();
        await Roles.SetPermissionsAsync("admin", new[] { P("order:all") });

        await Roles.SetPermissionsAsync("admin", Array.Empty<Permission>());

        Assert.Empty(await Roles.GetPermissionsAsync("admin"));
        Assert.Empty(await Roles.GetPermissionsAsync("never-seen"));
        Assert.Empty(await Roles.ListRolesAsync());
    }

    [Fact]
    public async Task Role_batch_read_returns_each_known_role_and_omits_others()
    {
        await SeedAsync();
        await Roles.SetPermissionsAsync("admin", new[] { P("order:all"), P("policy:manage") });
        await Roles.SetPermissionsAsync("editor", new[] { P("order:delete") });
        await Roles.SetPermissionsAsync("viewer", new[] { P("order:read.everyone") });

        var batch = await Roles.GetPermissionsAsync(new[] { "admin", "editor", "ghost", "admin" });

        Assert.Equal(new[] { "admin", "editor" }, batch.Select(b => b.RoleKey).OrderBy(k => k));
        Assert.Equal(2, batch.Single(b => b.RoleKey == "admin").Permissions.Count);
        Assert.Equal(new[] { P("order:delete") }, batch.Single(b => b.RoleKey == "editor").Permissions);
    }

    [Fact]
    public async Task Role_remove_and_list()
    {
        await SeedAsync();
        await Roles.SetPermissionsAsync("b-role", new[] { P("order:all") });
        await Roles.SetPermissionsAsync("a-role", new[] { P("order:all") });
        Assert.Equal(new[] { "a-role", "b-role" }, await Roles.ListRolesAsync());

        await Roles.RemoveRoleAsync("a-role");
        await Roles.RemoveRoleAsync("a-role");

        Assert.Equal(new[] { "b-role" }, await Roles.ListRolesAsync());
        Assert.Single(await Roles.GetPermissionsAsync("b-role"));
    }

    // ---- users ----

    [Fact]
    public async Task User_set_get_replace_remove_are_isolated_per_user()
    {
        await SeedAsync();

        await Users.SetPermissionsAsync("u1", new[] { P("order:all"), P("order:delete") });
        await Users.SetPermissionsAsync("u2", new[] { P("policy:manage") });
        Assert.Equal(2, (await Users.GetPermissionsAsync("u1")).Count);
        Assert.Equal(new[] { P("policy:manage") }, await Users.GetPermissionsAsync("u2"));

        await Users.SetPermissionsAsync("u1", new[] { P("order:all") });
        Assert.Equal(new[] { P("order:all") }, await Users.GetPermissionsAsync("u1"));

        await Users.RemoveAsync("u1");
        await Users.RemoveAsync("u1");
        Assert.Empty(await Users.GetPermissionsAsync("u1"));
        Assert.Single(await Users.GetPermissionsAsync("u2"));
    }

    // ---- defaults ----

    [Fact]
    public async Task Default_set_get_and_replace()
    {
        await SeedAsync();
        Assert.Empty(await Defaults.GetPermissionsAsync());

        await Defaults.SetPermissionsAsync(new[] { P("order:read.everyone") });
        Assert.Equal(new[] { P("order:read.everyone") }, await Defaults.GetPermissionsAsync());

        await Defaults.SetPermissionsAsync(new[] { P("order:all"), P("policy:manage") });
        Assert.Equal(2, (await Defaults.GetPermissionsAsync()).Count);

        await Defaults.SetPermissionsAsync(Array.Empty<Permission>());
        Assert.Empty(await Defaults.GetPermissionsAsync());
    }

    // ---- unit of work ----

    [Fact]
    public async Task UnitOfWork_runs_the_work_and_propagates_exceptions()
    {
        var ran = false;
        await UnitOfWork.ExecuteAsync(_ => { ran = true; return Task.CompletedTask; });
        Assert.True(ran);

        await Assert.ThrowsAsync<ArithmeticException>(
            () => UnitOfWork.ExecuteAsync(_ => throw new ArithmeticException()));
    }

    // ---- grants follow their permissions ----

    [Fact]
    public async Task Granting_a_permission_no_resource_declares_throws()
    {
        await SeedAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Roles.SetPermissionsAsync("admin", new[] { P("ghost:fly") }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Users.SetPermissionsAsync("u1", new[] { P("ghost:fly") }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Defaults.SetPermissionsAsync(new[] { P("ghost:fly") }));
        Assert.Empty(await Roles.GetPermissionsAsync("admin"));
    }

    [Fact]
    public async Task Deleting_a_resource_removes_every_grant_of_its_permissions()
    {
        await SeedAsync();
        await Roles.SetPermissionsAsync("admin", new[] { P("order:all"), P("policy:manage") });
        await Users.SetPermissionsAsync("u1", new[] { P("order:all") });
        await Defaults.SetPermissionsAsync(new[] { P("order:all"), P("policy:manage") });

        await Resources.DeleteAsync("order");

        Assert.Equal(new[] { P("policy:manage") }, await Roles.GetPermissionsAsync("admin"));
        Assert.Empty(await Users.GetPermissionsAsync("u1"));
        Assert.Equal(new[] { P("policy:manage") }, await Defaults.GetPermissionsAsync());
        Assert.Equal(new[] { "admin" }, await Roles.ListRolesAsync());
    }

    [Fact]
    public async Task Removing_a_permission_from_a_resource_removes_its_grants()
    {
        await Resources.CreateAsync(R("order", "order:read", "order:all"));
        await Roles.SetPermissionsAsync("admin", new[] { P("order:read"), P("order:all") });

        await Resources.UpdateAsync(R("order", "order:all"));

        Assert.Equal(new[] { P("order:all") }, await Roles.GetPermissionsAsync("admin"));
    }
}
