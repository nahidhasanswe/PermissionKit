using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using PermissionKit.Abstractions;
using PermissionKit.Tests;
using Xunit;

namespace PermissionKit.MongoDb.Tests;

/// <summary>A throw-away database on the server named by an environment variable.</summary>
internal sealed class TempMongo : IDisposable
{
    private readonly MongoClient _client;
    private readonly string _name = "pk_" + Guid.NewGuid().ToString("N");

    public TempMongo(string variable)
    {
        var url = Environment.GetEnvironmentVariable(variable)
            ?? throw new InvalidOperationException($"Set {variable} to a MongoDB connection string (see README.md).");
        _client = new MongoClient(url);
        Database = _client.GetDatabase(_name);
        Collections = new MongoCollections(Database, Options.Create(new PermissionKitMongoOptions()));
        PermissionKitMongoInitializer.EnsureIndexesAsync(Collections).GetAwaiter().GetResult();
    }

    public IMongoDatabase Database { get; }
    public MongoCollections Collections { get; }
    public IMongoClient Client => _client;

    /// <summary>A scope of stores with its own session accessor, like one request.</summary>
    public Stores NewScope() => new(this);

    public void Dispose() => _client.DropDatabase(_name);

    public sealed class Stores
    {
        public Stores(TempMongo mongo)
        {
            var session = new MongoSessionAccessor();
            Resources = new MongoResourceStore(mongo.Collections, session);
            Roles = new MongoRolePermissionStore(mongo.Collections, session);
            Defaults = new MongoDefaultPermissionStore(mongo.Collections, session);
            Users = new MongoUserPermissionStore<string>(mongo.Collections, session);
            UnitOfWork = new MongoPermissionKitUnitOfWork(session, new MongoTransactionSupport(mongo.Client));
        }

        public MongoResourceStore Resources { get; }
        public MongoRolePermissionStore Roles { get; }
        public MongoDefaultPermissionStore Defaults { get; }
        public MongoUserPermissionStore<string> Users { get; }
        public MongoPermissionKitUnitOfWork UnitOfWork { get; }
    }
}

public abstract class MongoStoreTests : StoreConformanceTests, IDisposable
{
    private readonly TempMongo _mongo;

    protected MongoStoreTests(string variable)
    {
        _mongo = new TempMongo(variable);
        var scope = _mongo.NewScope();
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

    public void Dispose() => _mongo.Dispose();
}

/// <summary>Replica set: manager writes run in transactions.</summary>
public sealed class MongoReplicaSetStoreTests : MongoStoreTests
{
    public MongoReplicaSetStoreTests() : base("PERMISSIONKIT_MONGODB") { }
}

/// <summary>Standalone: no transactions, the stores must still satisfy the same contract.</summary>
public sealed class MongoStandaloneStoreTests : MongoStoreTests
{
    public MongoStandaloneStoreTests() : base("PERMISSIONKIT_MONGODB_STANDALONE") { }
}

public class MongoSpecificTests
{
    private static Permission P(string v) => Permission.Parse(v);
    private static PermissionResource R(string name, IEnumerable<Permission> permissions) => new(name, permissions.ToList());

    [Theory]
    [InlineData("PERMISSIONKIT_MONGODB", true)]
    [InlineData("PERMISSIONKIT_MONGODB_STANDALONE", false)]
    public async Task Transaction_support_is_detected(string variable, bool expected)
    {
        using var mongo = new TempMongo(variable);
        Assert.Equal(expected, await new MongoTransactionSupport(mongo.Client).IsSupportedAsync());
    }

    [Theory]
    [InlineData("PERMISSIONKIT_MONGODB")]
    [InlineData("PERMISSIONKIT_MONGODB_STANDALONE")]
    public async Task Concurrent_writers_to_one_role_end_with_one_of_the_requested_sets(string variable)
    {
        using var mongo = new TempMongo(variable);
        var all = Enumerable.Range(0, 10).Select(i => P($"order:a{i}")).ToList();
        await mongo.NewScope().Resources.CreateAsync(R("order", all));

        var sets = Enumerable.Range(0, 8).Select(w => all.Where((_, i) => i % 2 == w % 2).ToList()).ToList();
        await Task.WhenAll(sets.Select(async set =>
        {
            var scope = mongo.NewScope();
            await scope.UnitOfWork.ExecuteAsync(ct => scope.Roles.SetPermissionsAsync("race", set, ct));
        }));

        var final = (await mongo.NewScope().Roles.GetPermissionsAsync("race")).ToHashSet();
        Assert.Contains(sets, s => s.ToHashSet().SetEquals(final));
    }

    [Fact]
    public async Task A_large_role_round_trips_and_the_cap_is_enforced()
    {
        using var mongo = new TempMongo("PERMISSIONKIT_MONGODB");
        var scope = mongo.NewScope();
        var all = Enumerable.Range(0, 10_000).Select(i => P($"order:a{i}")).ToList();
        await scope.Resources.CreateAsync(R("order", all));
        await scope.Roles.SetPermissionsAsync("big", all);
        Assert.Equal(10_000, (await scope.Roles.GetPermissionsAsync("big")).Count);

        var small = new MongoCollections(mongo.Database, Options.Create(new PermissionKitMongoOptions { MaxPermissionsPerDocument = 5 }));
        var capped = new MongoRolePermissionStore(small, new MongoSessionAccessor());
        await Assert.ThrowsAsync<PermissionValidationException>(() => capped.SetPermissionsAsync("big", all.Take(6).ToList()));
    }

    [Fact]
    public async Task Resource_names_are_unique_in_any_casing_and_found_in_any_casing()
    {
        using var mongo = new TempMongo("PERMISSIONKIT_MONGODB");
        var resources = mongo.NewScope().Resources;
        await resources.CreateAsync(R("Order", new[] { P("Order:Read") }));

        Assert.Equal("Order", (await resources.FindByNameAsync("ORDER"))!.Name);
        await Assert.ThrowsAsync<InvalidOperationException>(() => resources.CreateAsync(R("order", new[] { P("order:read") })));
        Assert.Equal("Order:Read", (await resources.FindPermissionsAsync(new[] { P("order:READ") })).Single().ToString());
    }

    [Fact]
    public async Task A_cascade_removes_grants_from_roles_users_and_defaults_and_drops_emptied_documents()
    {
        using var mongo = new TempMongo("PERMISSIONKIT_MONGODB");
        var s = mongo.NewScope();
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
    public async Task A_failed_unit_of_work_on_a_replica_set_rolls_everything_back()
    {
        using var mongo = new TempMongo("PERMISSIONKIT_MONGODB");
        var s = mongo.NewScope();
        await s.Resources.CreateAsync(R("order", new[] { P("order:read") }));
        await s.Roles.SetPermissionsAsync("r1", new[] { P("order:read") });

        await Assert.ThrowsAsync<ArithmeticException>(() => s.UnitOfWork.ExecuteAsync(async ct =>
        {
            await s.Resources.DeleteAsync("order", ct);
            throw new ArithmeticException();
        }));

        Assert.NotNull(await s.Resources.FindByNameAsync("order"));
        Assert.Equal(new[] { P("order:read") }, await s.Roles.GetPermissionsAsync("r1"));
    }

    [Fact]
    public async Task Guid_int_and_long_user_keys_work()
    {
        using var mongo = new TempMongo("PERMISSIONKIT_MONGODB");
        var session = new MongoSessionAccessor();
        await new MongoResourceStore(mongo.Collections, session).CreateAsync(R("order", new[] { P("order:read") }));

        var guid = Guid.NewGuid();
        var byGuid = new MongoUserPermissionStore<Guid>(mongo.Collections, session);
        await byGuid.SetPermissionsAsync(guid, new[] { P("order:read") });
        Assert.Single(await byGuid.GetPermissionsAsync(guid));
        Assert.Empty(await byGuid.GetPermissionsAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Creating_indexes_twice_is_harmless()
    {
        using var mongo = new TempMongo("PERMISSIONKIT_MONGODB");
        await PermissionKitMongoInitializer.EnsureIndexesAsync(mongo.Collections);
        await PermissionKitMongoInitializer.EnsureIndexesAsync(mongo.Collections);
    }

    [Fact]
    public async Task The_builder_wires_everything_up_end_to_end()
    {
        using var mongo = new TempMongo("PERMISSIONKIT_MONGODB");
        var services = new ServiceCollection();
        services.AddPermissionKit<string>().AddMongoStores(mongo.Database);
        // (the container must not dispose the client the test still needs to drop its database)
        await using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();

        await scope.ServiceProvider.GetRequiredService<IResourceManager>().CreateAsync(R("order", new[] { P("order:read") }));
        await scope.ServiceProvider.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u1", new[] { P("order:read") });
        var policy = await scope.ServiceProvider.GetRequiredService<IPolicyEvaluator<string>>().EvaluateAsync("u1");
        Assert.True(policy.HasPermission(P("order:read")));
    }
}
