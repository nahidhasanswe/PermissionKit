using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Amazon.DynamoDBv2;
using Amazon.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;
using PermissionKit.Tests;
using Xunit;

namespace PermissionKit.DynamoDb.Tests;

/// <summary>Throw-away tables (unique prefix) on the DynamoDB Local named by PERMISSIONKIT_DYNAMODB.</summary>
internal sealed class TempDynamo : IDisposable
{
    public TempDynamo(Action<PermissionKitDynamoDbOptions>? configure = null)
    {
        var url = Environment.GetEnvironmentVariable("PERMISSIONKIT_DYNAMODB")
            ?? throw new InvalidOperationException("Set PERMISSIONKIT_DYNAMODB to the DynamoDB Local URL (see README.md).");
        Client = new AmazonDynamoDBClient(new BasicAWSCredentials("local", "local"),
            new AmazonDynamoDBConfig { ServiceURL = url, AuthenticationRegion = "us-east-1" });
        Options = new PermissionKitDynamoDbOptions { TablePrefix = "pkt_" + Guid.NewGuid().ToString("N") + "_" };
        configure?.Invoke(Options);
        Tables = new DynamoTables(Client, Microsoft.Extensions.Options.Options.Create(Options));
        PermissionKitDynamoDbInitializer.EnsureTablesAsync(Tables).GetAwaiter().GetResult();
    }

    public AmazonDynamoDBClient Client { get; }
    public PermissionKitDynamoDbOptions Options { get; }
    public DynamoTables Tables { get; }

    public Stores NewScope() => new(Tables);

    public void Dispose()
    {
        PermissionKitDynamoDbInitializer.DeleteTablesAsync(Tables).GetAwaiter().GetResult();
        Client.Dispose();
    }

    public sealed class Stores
    {
        public Stores(DynamoTables tables)
        {
            Resources = new DynamoResourceStore(tables);
            Roles = new DynamoRolePermissionStore(tables);
            Defaults = new DynamoDefaultPermissionStore(tables);
            Users = new DynamoUserPermissionStore<string>(tables);
            UnitOfWork = new DynamoPermissionKitUnitOfWork();
        }

        public DynamoResourceStore Resources { get; }
        public DynamoRolePermissionStore Roles { get; }
        public DynamoDefaultPermissionStore Defaults { get; }
        public DynamoUserPermissionStore<string> Users { get; }
        public DynamoPermissionKitUnitOfWork UnitOfWork { get; }
    }
}

public sealed class DynamoStoreTests : StoreConformanceTests, IDisposable
{
    private readonly TempDynamo _dynamo = new();

    public DynamoStoreTests()
    {
        var scope = _dynamo.NewScope();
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

    public void Dispose() => _dynamo.Dispose();
}

public class DynamoSpecificTests
{
    private static Permission P(string v) => Permission.Parse(v);
    private static PermissionResource R(string name, IEnumerable<Permission> permissions) => new(name, permissions.ToList());

    [Fact]
    public async Task Concurrent_writers_to_one_role_end_with_one_of_the_requested_sets()
    {
        using var dynamo = new TempDynamo();
        var all = Enumerable.Range(0, 10).Select(i => P($"order:a{i}")).ToList();
        await dynamo.NewScope().Resources.CreateAsync(R("order", all));

        var sets = Enumerable.Range(0, 8).Select(w => all.Where((_, i) => i % 2 == w % 2).ToList()).ToList();
        await Task.WhenAll(sets.Select(async set =>
        {
            var scope = dynamo.NewScope();
            await scope.UnitOfWork.ExecuteAsync(ct => scope.Roles.SetPermissionsAsync("race", set, ct));
        }));

        var final = (await dynamo.NewScope().Roles.GetPermissionsAsync("race")).ToHashSet();
        Assert.Contains(sets, s => s.ToHashSet().SetEquals(final));
    }

    [Fact]
    public async Task Concurrent_creates_of_one_resource_let_exactly_one_win()
    {
        using var dynamo = new TempDynamo();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            try { await dynamo.NewScope().Resources.CreateAsync(R("order", new[] { P("order:read") })); return true; }
            catch (InvalidOperationException) { return false; }
        }));
        Assert.Equal(1, results.Count(r => r));
    }

    [Fact]
    public async Task A_large_role_round_trips_and_the_cap_is_enforced()
    {
        using var dynamo = new TempDynamo();
        var scope = dynamo.NewScope();
        var all = Enumerable.Range(0, 8_000).Select(i => P($"order:a{i}")).ToList();
        await scope.Resources.CreateAsync(R("order", all));
        await scope.Roles.SetPermissionsAsync("big", all);
        Assert.Equal(8_000, (await scope.Roles.GetPermissionsAsync("big")).Count);

        var small = new DynamoTables(dynamo.Client, Options.Create(new PermissionKitDynamoDbOptions
            { TablePrefix = dynamo.Options.TablePrefix, MaxPermissionsPerItem = 5 }));
        await Assert.ThrowsAsync<PermissionValidationException>(() => new DynamoRolePermissionStore(small).SetPermissionsAsync("big", all.Take(6).ToList()));
        await Assert.ThrowsAsync<PermissionValidationException>(() => new DynamoResourceStore(small).CreateAsync(R("order2", all.Take(6).Select(p => P("order2:" + p.Action)))));
    }

    [Fact]
    public async Task A_set_too_large_for_one_item_is_reported_as_a_validation_error()
    {
        using var dynamo = new TempDynamo(o => o.MaxPermissionsPerItem = int.MaxValue);
        var scope = dynamo.NewScope();
        var pad = new string('x', 200);
        var all = Enumerable.Range(0, 3_000).Select(i => P($"order:{pad}{i}")).ToList(); // ~600 KB
        await Assert.ThrowsAsync<PermissionValidationException>(() => scope.Resources.CreateAsync(R("order", all)));
    }

    [Fact]
    public async Task Resource_names_are_unique_in_any_casing_and_found_in_any_casing()
    {
        using var dynamo = new TempDynamo();
        var resources = dynamo.NewScope().Resources;
        await resources.CreateAsync(R("Order", new[] { P("Order:Read") }));

        Assert.Equal("Order", (await resources.FindByNameAsync("ORDER"))!.Name);
        await Assert.ThrowsAsync<InvalidOperationException>(() => resources.CreateAsync(R("order", new[] { P("order:read") })));
        Assert.Equal("Order:Read", (await resources.FindPermissionsAsync(new[] { P("order:READ") })).Single().ToString());
    }

    [Fact]
    public async Task A_resource_cannot_declare_another_resources_permission()
    {
        using var dynamo = new TempDynamo();
        await Assert.ThrowsAsync<PermissionValidationException>(
            () => dynamo.NewScope().Resources.CreateAsync(R("order", new[] { P("policy:manage") })));
    }

    [Fact]
    public async Task A_cascade_removes_grants_from_roles_users_and_defaults_and_drops_emptied_items()
    {
        using var dynamo = new TempDynamo();
        var s = dynamo.NewScope();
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
    public async Task A_cascade_over_many_grants_and_many_keys_completes()
    {
        using var dynamo = new TempDynamo();
        var s = dynamo.NewScope();
        var all = Enumerable.Range(0, 120).Select(i => P($"order:a{i}")).ToList();
        await s.Resources.CreateAsync(R("order", all));
        for (var i = 0; i < 30; i++) await s.Roles.SetPermissionsAsync("role" + i, all.Skip(i).Take(60).ToList());

        await s.Resources.DeleteAsync("order");

        Assert.Empty(await s.Roles.ListRolesAsync());
    }

    [Fact]
    public async Task Role_keys_are_case_sensitive_and_user_keys_of_other_types_work()
    {
        using var dynamo = new TempDynamo();
        var s = dynamo.NewScope();
        await s.Resources.CreateAsync(R("order", new[] { P("order:read") }));
        await s.Roles.SetPermissionsAsync("Admin", new[] { P("order:read") });
        Assert.Empty(await s.Roles.GetPermissionsAsync("admin"));

        var guid = Guid.NewGuid();
        var byGuid = new DynamoUserPermissionStore<Guid>(dynamo.Tables);
        await byGuid.SetPermissionsAsync(guid, new[] { P("order:read") });
        Assert.Single(await byGuid.GetPermissionsAsync(guid));
        var byInt = new DynamoUserPermissionStore<int>(dynamo.Tables);
        await byInt.SetPermissionsAsync(7, new[] { P("order:read") });
        Assert.Single(await byInt.GetPermissionsAsync(7));
        Assert.Empty(await byInt.GetPermissionsAsync(8));
    }

    [Fact]
    public async Task Creating_tables_twice_is_harmless()
    {
        using var dynamo = new TempDynamo();
        await PermissionKitDynamoDbInitializer.EnsureTablesAsync(dynamo.Tables);
        await PermissionKitDynamoDbInitializer.EnsureTablesAsync(dynamo.Tables);
    }

    [Fact]
    public async Task The_builder_wires_everything_up_end_to_end_and_leaves_the_client_alone()
    {
        using var dynamo = new TempDynamo();
        var services = new ServiceCollection();
        services.AddPermissionKit<string>().AddDynamoDbStores(dynamo.Client, o => o.TablePrefix = dynamo.Options.TablePrefix);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IAmazonDynamoDB));
        await using (var sp = services.BuildServiceProvider())
        {
            using var scope = sp.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IResourceManager>().CreateAsync(R("order", new[] { P("order:read") }));
            await scope.ServiceProvider.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u1", new[] { P("order:read") });
            var policy = await scope.ServiceProvider.GetRequiredService<IPolicyEvaluator<string>>().EvaluateAsync("u1");
            Assert.True(policy.HasPermission(P("order:read")));
            Assert.IsType<DynamoResourceStore>(scope.ServiceProvider.GetRequiredService<IResourceStore>());
        }
        // the client is still usable after the container was disposed
        await dynamo.Client.ListTablesAsync();
    }
}
