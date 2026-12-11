using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;
using PermissionKit.Tests;
using Permission = PermissionKit.Abstractions.Permission;
using Xunit;

namespace PermissionKit.CosmosDb.Tests;

/// <summary>A throw-away database on the account named by PERMISSIONKIT_COSMOSDB (a connection string).</summary>
internal sealed class TempCosmos : IDisposable
{
    private readonly CosmosClient _client;

    public TempCosmos(PermissionKitCosmosOptions? options = null)
    {
        var cs = Environment.GetEnvironmentVariable("PERMISSIONKIT_COSMOSDB")
            ?? throw new InvalidOperationException("Set PERMISSIONKIT_COSMOSDB to a Cosmos DB connection string (see README.md).");
        _client = new CosmosClient(cs, new CosmosClientOptions { ConnectionMode = ConnectionMode.Gateway, LimitToEndpoint = true });
        Options = options ?? new PermissionKitCosmosOptions();
        Database = _client.GetDatabase("pk_" + Guid.NewGuid().ToString("N"));
        PermissionKitCosmosInitializer.EnsureContainersAsync(Database, Options).GetAwaiter().GetResult();
        Context = new PermissionKitCosmosContext(Database, Microsoft.Extensions.Options.Options.Create(Options));
    }

    public PermissionKitCosmosOptions Options { get; }
    public Database Database { get; }
    public PermissionKitCosmosContext Context { get; }

    public Stores NewScope() => new(Context);

    public void Dispose()
    {
        try { Database.DeleteAsync().GetAwaiter().GetResult(); } finally { _client.Dispose(); }
    }

    public sealed class Stores
    {
        public Stores(PermissionKitCosmosContext context)
        {
            Resources = new CosmosResourceStore(context);
            Roles = new CosmosRolePermissionStore(context);
            Defaults = new CosmosDefaultPermissionStore(context);
            Users = new CosmosUserPermissionStore<string>(context);
            UnitOfWork = new CosmosPermissionKitUnitOfWork();
        }

        public CosmosResourceStore Resources { get; }
        public CosmosRolePermissionStore Roles { get; }
        public CosmosDefaultPermissionStore Defaults { get; }
        public CosmosUserPermissionStore<string> Users { get; }
        public CosmosPermissionKitUnitOfWork UnitOfWork { get; }
    }
}

public sealed class CosmosStoreTests : StoreConformanceTests, IDisposable
{
    private readonly TempCosmos _cosmos = new();

    public CosmosStoreTests()
    {
        var scope = _cosmos.NewScope();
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

    public void Dispose() => _cosmos.Dispose();
}

public class CosmosSpecificTests
{
    private static Permission P(string v) => Permission.Parse(v);
    private static PermissionResource R(string name, IEnumerable<Permission> permissions) => new(name, permissions.ToList());

    [Fact]
    public async Task Concurrent_writers_to_one_role_end_with_one_of_the_requested_sets()
    {
        using var cosmos = new TempCosmos();
        var all = Enumerable.Range(0, 10).Select(i => P($"order:a{i}")).ToList();
        await cosmos.NewScope().Resources.CreateAsync(R("order", all));

        var sets = Enumerable.Range(0, 8).Select(w => all.Where((_, i) => i % 2 == w % 2).ToList()).ToList();
        await Task.WhenAll(sets.Select(async set =>
        {
            var scope = cosmos.NewScope();
            await scope.UnitOfWork.ExecuteAsync(ct => scope.Roles.SetPermissionsAsync("race", set, ct));
        }));

        var final = (await cosmos.NewScope().Roles.GetPermissionsAsync("race")).ToHashSet();
        Assert.Contains(sets, s => s.ToHashSet().SetEquals(final));
    }

    [Fact]
    public async Task A_role_round_trips_and_the_cap_is_enforced()
    {
        using var cosmos = new TempCosmos();
        var scope = cosmos.NewScope();
        var all = Enumerable.Range(0, 2_000).Select(i => P($"order:a{i}")).ToList();
        await scope.Resources.CreateAsync(R("order", all));
        await scope.Roles.SetPermissionsAsync("big", all);
        Assert.Equal(2_000, (await scope.Roles.GetPermissionsAsync("big")).Count);

        var capped = new CosmosRolePermissionStore(new PermissionKitCosmosContext(
            cosmos.Context.Container, new PermissionKitCosmosOptions { MaxPermissionsPerDocument = 5 }));
        await Assert.ThrowsAsync<PermissionValidationException>(() => capped.SetPermissionsAsync("big", all.Take(6).ToList()));
    }

    [Fact]
    public async Task Resource_names_are_unique_in_any_casing_and_odd_characters_are_fine()
    {
        using var cosmos = new TempCosmos();
        var resources = cosmos.NewScope().Resources;
        await resources.CreateAsync(R("Order", new[] { P("Order:Read") }));

        Assert.Equal("Order", (await resources.FindByNameAsync("ORDER"))!.Name);
        await Assert.ThrowsAsync<InvalidOperationException>(() => resources.CreateAsync(R("order", new[] { P("order:read") })));
        Assert.Equal("Order:Read", (await resources.FindPermissionsAsync(new[] { P("order:READ") })).Single().ToString());

        // '/' and '#' are not allowed in Cosmos ids; role keys with them must still work (they are partition keys).
        await resources.CreateAsync(R("a-b", new[] { P("a-b:read") }));
        var roles = cosmos.NewScope().Roles;
        await roles.SetPermissionsAsync("team/ops#1", new[] { P("a-b:read") });
        Assert.Equal(new[] { "team/ops#1" }, await roles.ListRolesAsync());
        Assert.Equal("team/ops#1", (await roles.GetPermissionsAsync(new[] { "team/ops#1" })).Single().RoleKey);
    }

    [Fact]
    public async Task A_cascade_removes_grants_from_roles_users_and_defaults_and_drops_emptied_items()
    {
        using var cosmos = new TempCosmos();
        var s = cosmos.NewScope();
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
    public async Task Guid_int_and_long_user_keys_work()
    {
        using var cosmos = new TempCosmos();
        await new CosmosResourceStore(cosmos.Context).CreateAsync(R("order", new[] { P("order:read") }));

        var guid = Guid.NewGuid();
        var byGuid = new CosmosUserPermissionStore<Guid>(cosmos.Context);
        await byGuid.SetPermissionsAsync(guid, new[] { P("order:read") });
        Assert.Single(await byGuid.GetPermissionsAsync(guid));
        Assert.Empty(await byGuid.GetPermissionsAsync(Guid.NewGuid()));

        var byInt = new CosmosUserPermissionStore<int>(cosmos.Context);
        await byInt.SetPermissionsAsync(7, new[] { P("order:read") });
        Assert.Single(await byInt.GetPermissionsAsync(7));
        Assert.Empty(await byInt.GetPermissionsAsync(8));

        var byLong = new CosmosUserPermissionStore<long>(cosmos.Context);
        await byLong.SetPermissionsAsync(1L << 40, new[] { P("order:read") });
        Assert.Single(await byLong.GetPermissionsAsync(1L << 40));
    }

    [Fact]
    public async Task Creating_the_container_twice_is_harmless()
    {
        using var cosmos = new TempCosmos();
        await PermissionKitCosmosInitializer.EnsureContainersAsync(cosmos.Database, cosmos.Options);
        await PermissionKitCosmosInitializer.EnsureContainersAsync(cosmos.Database, cosmos.Options);
    }

    [Fact]
    public async Task The_builder_wires_everything_up_end_to_end()
    {
        using var cosmos = new TempCosmos();
        var services = new ServiceCollection();
        services.AddPermissionKit<string>().AddCosmosDbStores(cosmos.Database);
        await using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();

        await scope.ServiceProvider.GetRequiredService<IResourceManager>().CreateAsync(R("order", new[] { P("order:read") }));
        await scope.ServiceProvider.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u1", new[] { P("order:read") });
        var policy = await scope.ServiceProvider.GetRequiredService<IPolicyEvaluator<string>>().EvaluateAsync("u1");
        Assert.True(policy.HasPermission(P("order:read")));
    }
}
