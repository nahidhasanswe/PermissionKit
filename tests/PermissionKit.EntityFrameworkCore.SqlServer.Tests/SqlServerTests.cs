using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PermissionKit.Abstractions;
using PermissionKit.Tests;
using Xunit;

namespace PermissionKit.EntityFrameworkCore.SqlServer.Tests;

/// <summary>A throw-away database on the server named by PERMISSIONKIT_SQLSERVER.</summary>
internal sealed class TempDatabase : IDisposable
{
    private readonly string _master;
    private readonly string _name = "pk_" + Guid.NewGuid().ToString("N");

    public TempDatabase()
    {
        _master = Environment.GetEnvironmentVariable("PERMISSIONKIT_SQLSERVER")
            ?? throw new InvalidOperationException("Set PERMISSIONKIT_SQLSERVER to a SQL Server connection string (see README.md).");
        Exec($"CREATE DATABASE [{_name}]");
    }

    public string ConnectionString => new SqlConnectionStringBuilder(_master) { InitialCatalog = _name }.ConnectionString;

    public PermissionKitDbContext<TKey> CreateContext<TKey>(PermissionKitEfOptions? options = null) where TKey : notnull
    {
        var db = new PermissionKitDbContext<TKey>(
            new DbContextOptionsBuilder<PermissionKitDbContext<TKey>>().UseSqlServer(ConnectionString, o => o.EnableRetryOnFailure()).Options, options);
        db.Database.EnsureCreated();
        return db;
    }

    public void Dispose()
    {
        SqlConnection.ClearAllPools();
        Exec($"ALTER DATABASE [{_name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_name}]");
    }

    private void Exec(string sql)
    {
        using var c = new SqlConnection(_master);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}

/// <summary>The same contract the in-memory and SQLite stores pass, on SQL Server (with its retrying execution strategy on).</summary>
public sealed class SqlServerStoreTests : StoreConformanceTests, IDisposable
{
    private readonly TempDatabase _database = new();
    private readonly PermissionKitDbContext<string> _db;

    public SqlServerStoreTests()
    {
        _db = _database.CreateContext<string>();
        Resources = new EfResourceStore<PermissionKitDbContext<string>>(_db);
        Roles = new EfRolePermissionStore<PermissionKitDbContext<string>>(_db);
        Users = new EfUserPermissionStore<PermissionKitDbContext<string>, string>(_db);
        Defaults = new EfDefaultPermissionStore<PermissionKitDbContext<string>>(_db);
        UnitOfWork = new EfPermissionKitUnitOfWork<PermissionKitDbContext<string>>(_db);
    }

    protected override IResourceStore Resources { get; }
    protected override IRolePermissionStore Roles { get; }
    protected override IUserPermissionStore<string> Users { get; }
    protected override IDefaultPermissionStore Defaults { get; }
    protected override IPermissionKitUnitOfWork UnitOfWork { get; }

    public void Dispose() { _db.Dispose(); _database.Dispose(); }
}

public class SqlServerSpecificTests
{
    private static Permission P(string v) => Permission.Parse(v);

    [Fact]
    public async Task Lookups_far_beyond_the_2100_parameter_limit_work()
    {
        using var database = new TempDatabase();
        using var db = database.CreateContext<string>();
        var resources = new EfResourceStore<PermissionKitDbContext<string>>(db);
        var roles = new EfRolePermissionStore<PermissionKitDbContext<string>>(db);
        var all = Enumerable.Range(0, 3000).Select(i => P($"order:a{i}")).ToList();
        await resources.CreateAsync(new PermissionResource("order", all));

        Assert.Equal(3000, (await resources.FindPermissionsAsync(all)).Count);
        await roles.SetPermissionsAsync("big", all);
        Assert.Equal(3000, (await roles.GetPermissionsAsync("big")).Count);
        for (var i = 0; i < 2500; i++) await roles.SetPermissionsAsync($"r{i}", new[] { all[i] });
        Assert.Equal(2500, (await roles.GetPermissionsAsync(Enumerable.Range(0, 2500).Select(i => $"r{i}"))).Count);
    }

    [Fact]
    public async Task Case_insensitive_uniqueness_and_lookup_hold()
    {
        using var database = new TempDatabase();
        using var db = database.CreateContext<string>();
        var resources = new EfResourceStore<PermissionKitDbContext<string>>(db);
        await resources.CreateAsync(new PermissionResource("Order", new[] { P("Order:Read") }));

        Assert.NotNull(await resources.FindByNameAsync("ORDER"));
        Assert.Single(await resources.FindPermissionsAsync(new[] { P("order:READ") }));
        await Assert.ThrowsAnyAsync<Exception>(() => resources.CreateAsync(new PermissionResource("order", new[] { P("order:read") })));
    }

    [Fact]
    public async Task Over_long_values_are_rejected_before_they_can_be_truncated_or_fail_in_the_database()
    {
        using var database = new TempDatabase();
        using var db = database.CreateContext<string>();
        var resources = new EfResourceStore<PermissionKitDbContext<string>>(db);
        var roles = new EfRolePermissionStore<PermissionKitDbContext<string>>(db);
        await Assert.ThrowsAsync<PermissionValidationException>(() =>
            resources.CreateAsync(new PermissionResource("order", new[] { P($"order:{new string('a', 65)}") })));
        await Assert.ThrowsAsync<PermissionValidationException>(() =>
            roles.SetPermissionsAsync(new string('r', 451), Array.Empty<Permission>()));
    }

    [Fact]
    public async Task A_stale_update_through_a_second_context_is_rejected()
    {
        using var database = new TempDatabase();
        using var first = database.CreateContext<string>();
        using var second = database.CreateContext<string>();
        await new EfResourceStore<PermissionKitDbContext<string>>(first)
            .CreateAsync(new PermissionResource("order", new[] { P("order:read") }));

        var stale = await first.Set<PkResource>().FirstAsync();
        await new EfResourceStore<PermissionKitDbContext<string>>(second)
            .UpdateAsync(new PermissionResource("order", new[] { P("order:read"), P("order:write") }));

        stale.Name = "Renamed";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => first.SaveChangesAsync());
    }

    [Fact]
    public async Task Concurrent_writers_to_one_role_end_with_one_of_the_requested_sets()
    {
        using var database = new TempDatabase();
        using (var seed = database.CreateContext<string>())
            await new EfResourceStore<PermissionKitDbContext<string>>(seed)
                .CreateAsync(new PermissionResource("order", Enumerable.Range(0, 10).Select(i => P($"order:a{i}")).ToList()));

        var sets = Enumerable.Range(0, 8).Select(w => Enumerable.Range(0, 10).Where(i => i % 2 == w % 2).Select(i => P($"order:a{i}")).ToList()).ToList();
        var tasks = sets.Select(async set =>
        {
            using var db = database.CreateContext<string>();
            var store = new EfRolePermissionStore<PermissionKitDbContext<string>>(db);
            var uow = new EfPermissionKitUnitOfWork<PermissionKitDbContext<string>>(db);
            await uow.ExecuteAsync(ct => store.SetPermissionsAsync("race", set, ct));
        }).ToList();
        await Task.WhenAll(tasks);   // none may fail with a unique-index error

        using var check = database.CreateContext<string>();
        var final = (await new EfRolePermissionStore<PermissionKitDbContext<string>>(check).GetPermissionsAsync("race")).ToHashSet();
        Assert.Contains(sets, s => s.ToHashSet().SetEquals(final));
    }
}
