using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using PermissionKit.Abstractions;
using PermissionKit.Tests;
using Raven.Client.Documents;
using Raven.Client.ServerWide;
using Raven.Client.ServerWide.Operations;
using Xunit;

namespace PermissionKit.RavenDb.Tests;

/// <summary>A throw-away database on the server named by PERMISSIONKIT_RAVENDB.</summary>
internal sealed class TempRaven : IDisposable
{
    private readonly string _name = "pk_" + Guid.NewGuid().ToString("N");

    public TempRaven()
    {
        var url = Environment.GetEnvironmentVariable("PERMISSIONKIT_RAVENDB")
            ?? throw new InvalidOperationException("Set PERMISSIONKIT_RAVENDB to the RavenDB server URL (see README.md).");
        Store = new DocumentStore { Urls = new[] { url }, Database = _name };
        Store.Initialize();
        Store.Maintenance.Server.Send(new CreateDatabaseOperation(new DatabaseRecord(_name)));
        PermissionKitRavenInitializer.EnsureIndexesAsync(Store).GetAwaiter().GetResult();
    }

    public IDocumentStore Store { get; }

    /// <summary>A scope of stores with its own session accessor, like one request.</summary>
    public Stores NewScope(PermissionKitRavenOptions? options = null) => new(Store, options);

    public void Dispose()
    {
        Store.Maintenance.Server.Send(new DeleteDatabasesOperation(_name, hardDelete: true));
        Store.Dispose();
    }

    public sealed class Stores
    {
        public Stores(IDocumentStore store, PermissionKitRavenOptions? options)
        {
            var accessor = new RavenSessionAccessor(store, options);
            Resources = new RavenResourceStore(accessor);
            Roles = new RavenRolePermissionStore(accessor);
            Defaults = new RavenDefaultPermissionStore(accessor);
            Users = new RavenUserPermissionStore<string>(accessor);
            UnitOfWork = new RavenPermissionKitUnitOfWork(accessor);
        }

        public RavenResourceStore Resources { get; }
        public RavenRolePermissionStore Roles { get; }
        public RavenDefaultPermissionStore Defaults { get; }
        public RavenUserPermissionStore<string> Users { get; }
        public RavenPermissionKitUnitOfWork UnitOfWork { get; }
    }
}

public sealed class RavenStoreTests : StoreConformanceTests, IDisposable
{
    private readonly TempRaven _raven = new();

    public RavenStoreTests()
    {
        var scope = _raven.NewScope();
        Resources = scope.Resources;
        Roles = scope.Roles;
        Users = scope.Users;
        Defaults = scope.Defaults;
        UnitOfWork = scope.UnitOfWork;
    }

    protected override IResourceStore Resources { get; }
    protected override IRolePermissionStore Roles { get; }
    protected override IUserPermissionStore<string> Users { get; }
    protected override IDefaultPermissionStore Defaults { get; }
    protected override IPermissionKitUnitOfWork UnitOfWork { get; }

    public void Dispose() => _raven.Dispose();
}

public class RavenSpecificTests
{
    private static Permission P(string v) => Permission.Parse(v);
    private static PermissionResource R(string name, IEnumerable<Permission> permissions) => new(name, permissions.ToList());

    [Fact]
    public async Task Concurrent_writers_to_one_role_end_with_one_of_the_requested_sets()
    {
        using var raven = new TempRaven();
        var all = Enumerable.Range(0, 10).Select(i => P($"order:a{i}")).ToList();
        await raven.NewScope().Resources.CreateAsync(R("order", all));

        var sets = Enumerable.Range(0, 8).Select(w => all.Where((_, i) => i % 2 == w % 2).ToList()).ToList();
        await Task.WhenAll(sets.Select(async set =>
        {
            var scope = raven.NewScope();
            await scope.UnitOfWork.ExecuteAsync(ct => scope.Roles.SetPermissionsAsync("race", set, ct));
        }));

        var final = (await raven.NewScope().Roles.GetPermissionsAsync("race")).ToHashSet();
        Assert.Contains(sets, s => s.ToHashSet().SetEquals(final));
    }

    [Fact]
    public async Task Concurrent_writers_outside_a_unit_of_work_also_converge()
    {
        using var raven = new TempRaven();
        var all = Enumerable.Range(0, 6).Select(i => P($"order:a{i}")).ToList();
        await raven.NewScope().Resources.CreateAsync(R("order", all));
        var sets = Enumerable.Range(0, 6).Select(w => all.Take(w + 1).ToList()).ToList();
        await Task.WhenAll(sets.Select(set => raven.NewScope().Roles.SetPermissionsAsync("race", set)));
        var final = (await raven.NewScope().Roles.GetPermissionsAsync("race")).ToHashSet();
        Assert.Contains(sets, s => s.ToHashSet().SetEquals(final));
    }

    [Fact]
    public async Task Racing_creators_of_one_resource_produce_exactly_one_winner()
    {
        using var raven = new TempRaven();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            try { await raven.NewScope().Resources.CreateAsync(R("order", new[] { P($"order:a{i}") })); return true; }
            catch (InvalidOperationException) { return false; }
        }));
        Assert.Equal(1, results.Count(r => r));
    }

    [Fact]
    public async Task A_large_role_round_trips_and_the_cap_is_enforced()
    {
        using var raven = new TempRaven();
        var scope = raven.NewScope();
        var all = Enumerable.Range(0, 10_000).Select(i => P($"order:a{i}")).ToList();
        await scope.Resources.CreateAsync(R("order", all));
        await scope.Roles.SetPermissionsAsync("big", all);
        Assert.Equal(10_000, (await scope.Roles.GetPermissionsAsync("big")).Count);

        var capped = raven.NewScope(new PermissionKitRavenOptions { MaxPermissionsPerDocument = 5 });
        await Assert.ThrowsAsync<PermissionValidationException>(() => capped.Roles.SetPermissionsAsync("big", all.Take(6).ToList()));
        await Assert.ThrowsAsync<PermissionValidationException>(() => capped.Resources.CreateAsync(R("x", all.Take(6).ToList())));
    }

    [Fact]
    public async Task A_large_resource_cascades_to_every_grant()
    {
        using var raven = new TempRaven();
        var s = raven.NewScope();
        var all = Enumerable.Range(0, 1_500).Select(i => P($"order:a{i}")).ToList();
        await s.Resources.CreateAsync(R("order", all));
        await s.Roles.SetPermissionsAsync("big", all);
        await s.Users.SetPermissionsAsync("u1", all.Take(10).ToList());
        await s.Resources.DeleteAsync("order");
        Assert.Empty(await s.Roles.GetPermissionsAsync("big"));
        Assert.Empty(await s.Users.GetPermissionsAsync("u1"));
        Assert.Empty(await s.Roles.ListRolesAsync());
    }

    [Fact]
    public async Task Names_are_case_insensitive_but_role_and_user_keys_are_not()
    {
        using var raven = new TempRaven();
        var s = raven.NewScope();
        await s.Resources.CreateAsync(R("Order", new[] { P("Order:Read") }));

        Assert.Equal("Order", (await s.Resources.FindByNameAsync("ORDER"))!.Name);
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.Resources.CreateAsync(R("order", new[] { P("order:read") })));
        Assert.Equal("Order:Read", (await s.Resources.FindPermissionsAsync(new[] { P("order:READ") })).Single().ToString());

        await s.Roles.SetPermissionsAsync("Admin", new[] { P("order:READ") });
        Assert.Empty(await s.Roles.GetPermissionsAsync("admin"));
        Assert.Single(await s.Roles.GetPermissionsAsync("Admin"));
        await s.Roles.SetPermissionsAsync("admin", new[] { P("order:read") });
        Assert.Equal(new[] { "Admin", "admin" }, await s.Roles.ListRolesAsync());
        await s.Users.SetPermissionsAsync("U/1 é", new[] { P("order:read") });
        Assert.Empty(await s.Users.GetPermissionsAsync("u/1 É"));
        Assert.Single(await s.Users.GetPermissionsAsync("U/1 é"));
    }

    [Fact]
    public async Task A_cascade_removes_grants_from_roles_users_and_defaults_and_drops_emptied_documents()
    {
        using var raven = new TempRaven();
        var s = raven.NewScope();
        await s.Resources.CreateAsync(R("order", new[] { P("order:read"), P("order:write") }));
        await s.Roles.SetPermissionsAsync("r1", new[] { P("order:read") });
        await s.Roles.SetPermissionsAsync("r2", new[] { P("order:read"), P("order:write") });
        await s.Users.SetPermissionsAsync("u1", new[] { P("order:read") });
        await s.Defaults.SetPermissionsAsync(new[] { P("order:read") });

        await s.UnitOfWork.ExecuteAsync(ct => s.Resources.UpdateAsync(R("order", new[] { P("order:write") }), ct));

        Assert.Equal(new[] { "r2" }, await s.Roles.ListRolesAsync());
        Assert.Equal(new[] { P("order:write") }, await s.Roles.GetPermissionsAsync("r2"));
        Assert.Empty(await s.Users.GetPermissionsAsync("u1"));
        Assert.Empty(await s.Defaults.GetPermissionsAsync());
    }

    [Fact]
    public async Task A_cascade_in_a_unit_of_work_also_reaches_grants_written_earlier_in_the_same_unit()
    {
        using var raven = new TempRaven();
        var s = raven.NewScope();
        await s.Resources.CreateAsync(R("order", new[] { P("order:read"), P("order:write") }));

        await s.UnitOfWork.ExecuteAsync(async ct =>
        {
            await s.Roles.SetPermissionsAsync("r1", new[] { P("order:read") }, ct);
            await s.Roles.SetPermissionsAsync("r2", new[] { P("order:read"), P("order:write") }, ct);
            Assert.Equal(new[] { "r1", "r2" }, await s.Roles.ListRolesAsync(ct)); // reads see the pending changes
            await s.Resources.DeleteAsync("order", ct);
            Assert.Null(await s.Resources.FindByNameAsync("order", ct));
        });

        Assert.Empty(await s.Roles.ListRolesAsync());
        Assert.Null(await s.Resources.FindByNameAsync("order"));
    }

    [Fact]
    public async Task Reads_inside_a_unit_of_work_see_its_pending_writes_and_nothing_is_visible_before_the_commit()
    {
        using var raven = new TempRaven();
        var s = raven.NewScope();
        var other = raven.NewScope();

        await s.UnitOfWork.ExecuteAsync(async ct =>
        {
            await s.Resources.CreateAsync(R("order", new[] { P("order:read") }), ct);
            await s.Roles.SetPermissionsAsync("r1", new[] { P("order:read") }, ct); // validated against the pending resource
            Assert.Single(await s.Roles.GetPermissionsAsync("r1", ct));
            Assert.Single(await s.Resources.FindPermissionsAsync(new[] { P("order:read") }, ct));
            Assert.Null(await other.Resources.FindByNameAsync("order", ct));
            Assert.Empty(await other.Roles.GetPermissionsAsync("r1", ct));
        });

        Assert.Single(await other.Roles.GetPermissionsAsync("r1"));
    }

    [Fact]
    public async Task A_failed_unit_of_work_rolls_everything_back()
    {
        using var raven = new TempRaven();
        var s = raven.NewScope();
        await s.Resources.CreateAsync(R("order", new[] { P("order:read") }));
        await s.Roles.SetPermissionsAsync("r1", new[] { P("order:read") });

        await Assert.ThrowsAsync<ArithmeticException>(() => s.UnitOfWork.ExecuteAsync(async ct =>
        {
            await s.Resources.DeleteAsync("order", ct);
            await s.Resources.CreateAsync(R("other", new[] { P("other:x") }), ct);
            await s.Users.SetPermissionsAsync("u9", Array.Empty<Permission>(), ct);
            throw new ArithmeticException();
        }));

        Assert.NotNull(await s.Resources.FindByNameAsync("order"));
        Assert.Null(await s.Resources.FindByNameAsync("other"));
        Assert.Equal(new[] { P("order:read") }, await s.Roles.GetPermissionsAsync("r1"));
        // the scope is usable again afterwards (writes outside a unit of work save immediately)
        await s.Roles.SetPermissionsAsync("r2", new[] { P("order:read") });
        Assert.Single(await raven.NewScope().Roles.GetPermissionsAsync("r2"));
    }

    [Fact]
    public async Task A_unit_of_work_is_atomic_when_a_conflicting_writer_commits_first_and_the_work_is_repeated()
    {
        using var raven = new TempRaven();
        var s = raven.NewScope();
        await s.Resources.CreateAsync(R("order", new[] { P("order:read"), P("order:write") }));
        await s.Roles.SetPermissionsAsync("r1", new[] { P("order:read") });

        var runs = 0;
        await s.UnitOfWork.ExecuteAsync(async ct =>
        {
            runs++;
            var current = await s.Roles.GetPermissionsAsync("r1", ct);
            if (runs == 1) await raven.NewScope().Roles.SetPermissionsAsync("r1", new[] { P("order:write") }); // someone else commits meanwhile
            await s.Roles.SetPermissionsAsync("r1", current.Concat(new[] { P("order:write"), P("order:read") }).Distinct().ToList(), ct);
        });

        Assert.Equal(2, runs);
        Assert.Equal(2, (await raven.NewScope().Roles.GetPermissionsAsync("r1")).Count);
    }

    [Fact]
    public async Task Granting_in_a_unit_of_work_that_races_a_resource_delete_cannot_leave_a_dangling_grant()
    {
        using var raven = new TempRaven();
        var s = raven.NewScope();
        await s.Resources.CreateAsync(R("order", new[] { P("order:read") }));

        var runs = 0;
        Exception? error = null;
        try
        {
            await s.UnitOfWork.ExecuteAsync(async ct =>
            {
                runs++;
                var found = await s.Resources.FindPermissionsAsync(new[] { P("order:read") }, ct);
                if (runs == 1) await raven.NewScope().Resources.DeleteAsync("order"); // resource disappears after we validated
                await s.Roles.SetPermissionsAsync("r1", found, ct);
            });
        }
        catch (Exception e) { error = e; }

        // second run: FindPermissions is empty, so the (empty) grant is a no-op; either way nothing dangles
        Assert.Null(error);
        Assert.Equal(2, runs);
        Assert.Empty(await raven.NewScope().Roles.GetPermissionsAsync("r1"));
    }

    [Fact]
    public async Task Resource_listing_pages_and_filters_beyond_one_server_page()
    {
        using var raven = new TempRaven();
        var s = raven.NewScope();
        for (var i = 0; i < 30; i++) await s.Resources.CreateAsync(R($"res{i:00}", new[] { P($"res{i:00}:read") }));
        Assert.Equal(30, (await s.Resources.ListAsync(null, 0, 1000)).Count);
        Assert.Equal(new[] { "res10", "res11" }, (await s.Resources.ListAsync(null, 10, 2)).Select(r => r.Name));
        Assert.Equal(new[] { "res21", "res22" }, (await s.Resources.ListAsync("RES2", 1, 2)).Select(r => r.Name));
    }

    [Fact]
    public async Task Guid_and_int_user_keys_work()
    {
        using var raven = new TempRaven();
        var accessor = new RavenSessionAccessor(raven.Store);
        await new RavenResourceStore(accessor).CreateAsync(R("order", new[] { P("order:read") }));

        var guid = Guid.NewGuid();
        var byGuid = new RavenUserPermissionStore<Guid>(accessor);
        await byGuid.SetPermissionsAsync(guid, new[] { P("order:read") });
        Assert.Single(await byGuid.GetPermissionsAsync(guid));
        Assert.Empty(await byGuid.GetPermissionsAsync(Guid.NewGuid()));
        var byInt = new RavenUserPermissionStore<int>(accessor);
        await byInt.SetPermissionsAsync(7, new[] { P("order:read") });
        Assert.Single(await byInt.GetPermissionsAsync(7));
    }

    [Fact]
    public async Task Creating_indexes_twice_is_harmless()
    {
        using var raven = new TempRaven();
        await PermissionKitRavenInitializer.EnsureIndexesAsync(raven.Store);
        await PermissionKitRavenInitializer.EnsureIndexesAsync(raven.Store);
    }

    [Fact]
    public async Task The_builder_wires_everything_up_end_to_end_and_never_disposes_the_store()
    {
        using var raven = new TempRaven();
        var services = new ServiceCollection();
        services.AddPermissionKit<string>().AddRavenDbStores(raven.Store, o => o.MaxConcurrencyRetries = 3);
        await using (var sp = services.BuildServiceProvider())
        {
            using var scope = sp.CreateScope();
            Assert.IsType<RavenResourceStore>(scope.ServiceProvider.GetRequiredService<IResourceStore>());
            Assert.IsType<RavenPermissionKitUnitOfWork>(scope.ServiceProvider.GetRequiredService<IPermissionKitUnitOfWork>());
            await scope.ServiceProvider.GetRequiredService<IResourceManager>().CreateAsync(R("order", new[] { P("order:read") }));
            await scope.ServiceProvider.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u1", new[] { P("order:read") });
            var policy = await scope.ServiceProvider.GetRequiredService<IPolicyEvaluator<string>>().EvaluateAsync("u1");
            Assert.True(policy.HasPermission(P("order:read")));
        }
        Assert.False(raven.Store.WasDisposed);
    }
}
