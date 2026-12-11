using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PermissionKit.Abstractions;
using Xunit;

namespace PermissionKit.EntityFrameworkCore.Tests;

public class EfBehaviourTests
{
    private static Permission P(string v) => Permission.Parse(v);
    private static PermissionResource R(string name, params string[] permissions) => new(name, permissions.Select(P).ToList());
    private static PermissionKitDbContext<string> Db(out SqliteConnection connection)
    {
        var created = Sqlite.Create<string>();
        connection = created.Connection;
        return created.Db;
    }

    [Fact]
    public async Task Deleting_a_resource_removes_every_grant_of_its_permissions()
    {
        using var db = Db(out var connection); using var _ = connection;
        var resources = new EfResourceStore<PermissionKitDbContext<string>>(db);
        var roles = new EfRolePermissionStore<PermissionKitDbContext<string>>(db);
        var users = new EfUserPermissionStore<PermissionKitDbContext<string>, string>(db);
        var defaults = new EfDefaultPermissionStore<PermissionKitDbContext<string>>(db);
        await resources.CreateAsync(R("order", "order:all"));
        await resources.CreateAsync(R("policy", "policy:manage"));
        await roles.SetPermissionsAsync("admin", new[] { P("order:all"), P("policy:manage") });
        await users.SetPermissionsAsync("u1", new[] { P("order:all") });
        await defaults.SetPermissionsAsync(new[] { P("order:all") });

        await resources.DeleteAsync("order");

        Assert.Equal(new[] { P("policy:manage") }, await roles.GetPermissionsAsync("admin"));
        Assert.Empty(await users.GetPermissionsAsync("u1"));
        Assert.Empty(await defaults.GetPermissionsAsync());
    }

    [Fact]
    public async Task Removing_a_permission_from_a_resource_removes_its_grants()
    {
        using var db = Db(out var connection); using var _ = connection;
        var resources = new EfResourceStore<PermissionKitDbContext<string>>(db);
        var roles = new EfRolePermissionStore<PermissionKitDbContext<string>>(db);
        await resources.CreateAsync(R("order", "order:read", "order:all"));
        await roles.SetPermissionsAsync("admin", new[] { P("order:read"), P("order:all") });

        await resources.UpdateAsync(R("order", "order:all"));

        Assert.Equal(new[] { P("order:all") }, await roles.GetPermissionsAsync("admin"));
    }

    [Fact]
    public async Task Granting_an_unknown_permission_throws()
    {
        using var db = Db(out var connection); using var _ = connection;
        var roles = new EfRolePermissionStore<PermissionKitDbContext<string>>(db);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => roles.SetPermissionsAsync("admin", new[] { P("ghost:fly") }));
        Assert.Contains("ghost:fly", ex.Message);
    }

    [Fact]
    public async Task Resource_names_are_unique_regardless_of_case()
    {
        using var db = Db(out var connection); using var _ = connection;
        var resources = new EfResourceStore<PermissionKitDbContext<string>>(db);
        await resources.CreateAsync(R("order", "order:read"));
        await Assert.ThrowsAsync<DbUpdateException>(() => resources.CreateAsync(R("ORDER", "ORDER:read")));
    }

    [Fact]
    public async Task UnitOfWork_rolls_back_every_write_when_the_work_fails()
    {
        using var db = Db(out var connection); using var _ = connection;
        var resources = new EfResourceStore<PermissionKitDbContext<string>>(db);
        var roles = new EfRolePermissionStore<PermissionKitDbContext<string>>(db);
        var uow = new EfPermissionKitUnitOfWork<PermissionKitDbContext<string>>(db);
        await resources.CreateAsync(R("order", "order:all", "order:read"));
        await roles.SetPermissionsAsync("admin", new[] { P("order:all") });

        await Assert.ThrowsAsync<InvalidOperationException>(() => uow.ExecuteAsync(async ct =>
        {
            await roles.SetPermissionsAsync("admin", new[] { P("order:read") }, ct);
            await roles.SetPermissionsAsync("editor", new[] { P("order:all") }, ct);
            throw new InvalidOperationException("boom");
        }));

        // No manual ChangeTracker.Clear(): the unit of work cleans up after itself.
        Assert.Equal(new[] { P("order:all") }, await roles.GetPermissionsAsync("admin"));
        Assert.Empty(await roles.GetPermissionsAsync("editor"));
        await roles.SetPermissionsAsync("editor", new[] { P("order:read") });
        Assert.Equal(new[] { P("order:read") }, await roles.GetPermissionsAsync("editor"));
    }

    [Fact]
    public async Task A_failed_write_does_not_poison_later_writes_on_the_same_context()
    {
        using var db = Db(out var connection); using var _ = connection;
        var resources = new EfResourceStore<PermissionKitDbContext<string>>(db);
        var roles = new EfRolePermissionStore<PermissionKitDbContext<string>>(db);
        await resources.CreateAsync(R("order", "order:read"));

        await Assert.ThrowsAsync<DbUpdateException>(() => resources.CreateAsync(R("ORDER", "ORDER:read")));

        // Before the fix the rejected rows stayed tracked and every following SaveChanges failed the same way.
        await resources.CreateAsync(R("policy", "policy:manage"));
        await roles.SetPermissionsAsync("admin", new[] { P("order:read"), P("policy:manage") });
        Assert.Equal(2, (await roles.GetPermissionsAsync("admin")).Count);
        Assert.Equal(2, (await resources.ListAsync(null, 0, 10)).Count);
    }

    [Fact]
    public async Task A_rolled_back_resource_update_does_not_leave_a_stale_concurrency_stamp()
    {
        using var db = Db(out var connection); using var _ = connection;
        var resources = new EfResourceStore<PermissionKitDbContext<string>>(db);
        var uow = new EfPermissionKitUnitOfWork<PermissionKitDbContext<string>>(db);
        await resources.CreateAsync(R("order", "order:read"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => uow.ExecuteAsync(async ct =>
        {
            await resources.UpdateAsync(R("order", "order:read", "order:write"), ct);
            throw new InvalidOperationException("boom");
        }));

        // The update was rolled back; a new one must still work (it used to throw DbUpdateConcurrencyException forever).
        Assert.Single((await resources.FindByNameAsync("order"))!.Permissions);
        await resources.UpdateAsync(R("order", "order:read", "order:delete"));
        Assert.Equal(2, (await resources.FindByNameAsync("order"))!.Permissions.Count);
    }

    [Fact]
    public async Task UnitOfWork_commits_and_joins_an_open_transaction()
    {
        using var db = Db(out var connection); using var _ = connection;
        var resources = new EfResourceStore<PermissionKitDbContext<string>>(db);
        var uow = new EfPermissionKitUnitOfWork<PermissionKitDbContext<string>>(db);

        await uow.ExecuteAsync(ct => resources.CreateAsync(R("order", "order:all"), ct));
        Assert.NotNull(await resources.FindByNameAsync("order"));

        await using var outer = await db.Database.BeginTransactionAsync();
        await uow.ExecuteAsync(ct => resources.CreateAsync(R("policy", "policy:manage"), ct));
        await outer.RollbackAsync();
        db.ChangeTracker.Clear();
        Assert.Null(await resources.FindByNameAsync("policy"));
    }

    [Fact]
    public void Model_uses_configured_table_names_and_prefixed_defaults()
    {
        var defaults = new PermissionKitDbContext<string>(
            new DbContextOptionsBuilder<PermissionKitDbContext<string>>().UseSqlite("DataSource=:memory:").Options);
        Assert.Equal("PkResources", defaults.Model.FindEntityType(typeof(PkResource))!.GetTableName());
        Assert.Equal("PkUserPermissions", defaults.Model.FindEntityType(typeof(PkUserPermission<string>))!.GetTableName());

        var options = new PermissionKitEfOptions { Schema = "auth" };
        options.TableNames.Resources = "Resource";
        options.TableNames.RolePermissions = "RolePermission";
        // EF caches one model per context type, so the custom-options context uses a closed type no other test touches.
        var custom = new PermissionKitDbContext<short>(
            new DbContextOptionsBuilder<PermissionKitDbContext<short>>().UseSqlite("DataSource=:memory:").Options, options);
        var entity = custom.Model.FindEntityType(typeof(PkResource))!;
        Assert.Equal("Resource", entity.GetTableName());
        Assert.Equal("auth", entity.GetSchema());
        Assert.Equal("RolePermission", custom.Model.FindEntityType(typeof(PkRolePermission))!.GetTableName());
    }

    [Fact]
    public void Model_has_no_relationship_to_host_user_or_role_tables()
    {
        using var db = Db(out var connection); using var _ = connection;
        var foreignKeyTargets = db.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys())
            .Select(fk => fk.PrincipalEntityType.ClrType).Distinct().ToList();
        Assert.All(foreignKeyTargets, t => Assert.True(t == typeof(PkResource) || t == typeof(PkResourcePermission)));
    }

    [Theory]
    [InlineData(typeof(int))]
    [InlineData(typeof(Guid))]
    [InlineData(typeof(long))]
    public async Task User_store_works_with_non_string_keys(Type keyType) =>
        await (Task)typeof(EfBehaviourTests).GetMethod(nameof(UserKeyRoundTrip), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(keyType).Invoke(null, null)!;

    private static async Task UserKeyRoundTrip<TUserKey>() where TUserKey : notnull
    {
        var (connection, db) = Sqlite.Create<TUserKey>();
        using var _ = connection; using var __ = db;
        var resources = new EfResourceStore<PermissionKitDbContext<TUserKey>>(db);
        var users = new EfUserPermissionStore<PermissionKitDbContext<TUserKey>, TUserKey>(db);
        await resources.CreateAsync(R("order", "order:all", "order:read"));
        var one = (TUserKey)Convert.ChangeType(typeof(TUserKey) == typeof(Guid) ? Guid.NewGuid() : 1, typeof(TUserKey));
        var two = (TUserKey)Convert.ChangeType(typeof(TUserKey) == typeof(Guid) ? Guid.NewGuid() : 2, typeof(TUserKey));

        await users.SetPermissionsAsync(one, new[] { P("order:all") });
        await users.SetPermissionsAsync(two, new[] { P("order:read") });

        Assert.Equal(new[] { P("order:all") }, await users.GetPermissionsAsync(one));
        Assert.Equal(new[] { P("order:read") }, await users.GetPermissionsAsync(two));
        await users.RemoveAsync(one);
        Assert.Empty(await users.GetPermissionsAsync(one));
        Assert.Single(await users.GetPermissionsAsync(two));
    }

    [Fact]
    public async Task End_to_end_through_dependency_injection()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var services = new ServiceCollection();
        services.AddDbContext<PermissionKitDbContext<string>>(o => o.UseSqlite(connection));
        services.AddPermissionKit<string>().AddEntityFrameworkStores<PermissionKitDbContext<string>>();
        using var sp = services.BuildServiceProvider();

        using (var setup = sp.CreateScope())
        {
            await setup.ServiceProvider.GetRequiredService<PermissionKitDbContext<string>>().Database.EnsureCreatedAsync();
            var resources = setup.ServiceProvider.GetRequiredService<IResourceManager>();
            await resources.SyncAsync(new[] { R("order", "order:read.everyone", "order:all"), R("policy", "policy:manage") });
            await setup.ServiceProvider.GetRequiredService<IDefaultPermissionStore>().SetPermissionsAsync(new[] { P("order:read.everyone") });
            await setup.ServiceProvider.GetRequiredService<IRolePermissionManager>().SetAsync("admin", new[] { P("policy:manage") });
            await setup.ServiceProvider.GetRequiredService<IUserPermissionManager<string>>().SetAsync("u1", new[] { P("order:all") });
            await Assert.ThrowsAsync<PermissionValidationException>(() =>
                setup.ServiceProvider.GetRequiredService<IRolePermissionManager>().SetAsync("admin", new[] { P("ghost:fly") }));
        }

        using var request = sp.CreateScope();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("sub", "u1"), new Claim(ClaimTypes.Role, "admin") }, "test"));
        var policy = await request.ServiceProvider.GetRequiredService<IPolicyEvaluator<string>>().EvaluateAsync(principal);
        var anonymous = await request.ServiceProvider.GetRequiredService<IPolicyEvaluator<string>>().EvaluateAsync(new ClaimsPrincipal(new ClaimsIdentity()));

        Assert.Equal(3, policy.Permissions.Count);
        Assert.True(policy.HasAnyPermission("policy:manage"));
        Assert.Equal(new[] { P("order:read.everyone") }, anonymous.Permissions);
    }
}

public class EfHardeningTests
{
    private static Permission P(string v) => Permission.Parse(v);
    private static PermissionResource R(string name, params string[] permissions) => new(name, permissions.Select(P).ToList());

    [Fact]
    public async Task Lookups_with_more_keys_than_one_IN_chunk_return_everything()
    {
        var (connection, db) = Sqlite.Create<string>(); using var _ = connection; using var __ = db;
        var resources = new EfResourceStore<PermissionKitDbContext<string>>(db);
        var roles = new EfRolePermissionStore<PermissionKitDbContext<string>>(db);
        var all = Enumerable.Range(0, 1200).Select(i => P($"order:a{i}")).ToList();
        await resources.CreateAsync(new PermissionResource("order", all));

        var found = await resources.FindPermissionsAsync(all.Concat(Enumerable.Range(0, 300).Select(i => P($"ghost:g{i}"))));
        Assert.Equal(1200, found.Count);

        await roles.SetPermissionsAsync("big", all);
        Assert.Equal(1200, (await roles.GetPermissionsAsync("big")).Count);

        for (var i = 0; i < 700; i++) await roles.SetPermissionsAsync($"role{i}", new[] { all[i] });
        Assert.Equal(700, (await roles.GetPermissionsAsync(Enumerable.Range(0, 700).Select(i => $"role{i}").Append("missing"))).Count);
    }

    [Fact]
    public async Task A_stale_concurrent_update_is_rejected_by_the_concurrency_stamp()
    {
        var (connection, first) = Sqlite.Create<string>(); using var _ = connection; using var __ = first;
        using var second = new PermissionKitDbContext<string>(
            new DbContextOptionsBuilder<PermissionKitDbContext<string>>().UseSqlite(connection).Options);
        await new EfResourceStore<PermissionKitDbContext<string>>(first).CreateAsync(R("order", "order:read"));

        var stale = await first.Set<PkResource>().FirstAsync();                  // loaded (and tracked) by the first context
        await new EfResourceStore<PermissionKitDbContext<string>>(second).UpdateAsync(R("order", "order:read", "order:write"));

        stale.Name = "Renamed";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => first.SaveChangesAsync());
    }

    [Fact]
    public async Task Update_keeps_the_stamp_when_nothing_changes_and_follows_casing_changes()
    {
        var (connection, db) = Sqlite.Create<string>(); using var _ = connection; using var __ = db;
        var resources = new EfResourceStore<PermissionKitDbContext<string>>(db);
        await resources.CreateAsync(R("order", "order:read.everyone"));
        Guid Stamp() => db.Set<PkResource>().AsNoTracking().Single().ConcurrencyStamp;
        var before = Stamp();

        await resources.UpdateAsync(R("order", "order:read.everyone"));
        Assert.Equal(before, Stamp());

        await resources.UpdateAsync(R("Order", "Order:Read.Everyone"));
        Assert.NotEqual(before, Stamp());
        var stored = (await resources.FindByNameAsync("order"))!;
        Assert.Equal("Order", stored.Name);
        Assert.Equal("Order:Read.Everyone", stored.Permissions.Single().ToString());
    }

    [Fact]
    public async Task Values_longer_than_the_columns_are_rejected_before_any_write()
    {
        var (connection, db) = Sqlite.Create<string>(); using var _ = connection; using var __ = db;
        var resources = new EfResourceStore<PermissionKitDbContext<string>>(db);
        var roles = new EfRolePermissionStore<PermissionKitDbContext<string>>(db);
        var users = new EfUserPermissionStore<PermissionKitDbContext<string>, string>(db);

        var longName = new string('n', 129);
        await Assert.ThrowsAsync<PermissionValidationException>(() => resources.CreateAsync(R(longName, $"{longName}:read")));
        await Assert.ThrowsAsync<PermissionValidationException>(() => resources.CreateAsync(R("order", $"order:{new string('a', 65)}")));
        await Assert.ThrowsAsync<PermissionValidationException>(() => resources.CreateAsync(R("order", $"order:read.{new string('s', 65)}")));
        await Assert.ThrowsAsync<PermissionValidationException>(() => roles.SetPermissionsAsync(new string('r', 451), Array.Empty<Permission>()));
        await Assert.ThrowsAsync<PermissionValidationException>(() => users.SetPermissionsAsync(new string('u', 451), Array.Empty<Permission>()));
        Assert.Empty(await resources.ListAsync(null, 0, 10));
    }

    [Fact]
    public async Task Managers_over_EF_report_a_duplicate_resource_as_a_validation_error()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var services = new ServiceCollection();
        services.AddDbContext<PermissionKitDbContext<string>>(o => o.UseSqlite(connection));
        services.AddPermissionKit<string>().AddEntityFrameworkStores<PermissionKitDbContext<string>>();
        using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PermissionKitDbContext<string>>().Database.EnsureCreatedAsync();
        var resources = scope.ServiceProvider.GetRequiredService<IResourceManager>();

        await resources.CreateAsync(R("order", "order:read"));
        await Assert.ThrowsAsync<PermissionValidationException>(() => resources.CreateAsync(R("ORDER", "ORDER:read")));
        await resources.CreateAsync(R("policy", "policy:manage"));   // the scope still works afterwards
    }
}
