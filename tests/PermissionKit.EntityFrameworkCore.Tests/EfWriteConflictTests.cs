using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;
using Xunit;

namespace PermissionKit.EntityFrameworkCore.Tests;

/// <summary>Simulates losing a race to another writer: the first N saves fail the way a unique-index conflict does.</summary>
public class EfWriteConflictTests
{
    private sealed class FailingSaves : SaveChangesInterceptor
    {
        public int FailuresLeft;
        public int Saves;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Saves);
            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                throw new DbUpdateException("simulated unique-index conflict");
            }
            return base.SavingChangesAsync(eventData, result, ct);
        }
    }

    private static Permission P(string v) => Permission.Parse(v);

    private static (SqliteConnection Connection, PermissionKitDbContext<string> Db, FailingSaves Saves) Create()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var saves = new FailingSaves();
        var db = new PermissionKitDbContext<string>(new DbContextOptionsBuilder<PermissionKitDbContext<string>>()
            .UseSqlite(connection).AddInterceptors(saves).Options);
        db.Database.EnsureCreated();
        return (connection, db, saves);
    }

    private static EfPermissionKitUnitOfWork<PermissionKitDbContext<string>> Uow(PermissionKitDbContext<string> db, int? maxAttempts) =>
        new(db, maxAttempts is null ? null : Options.Create(new PermissionKitEfWriteOptions { MaxAttempts = maxAttempts.Value }));

    private static async Task SeedAsync(PermissionKitDbContext<string> db)
    {
        await new EfResourceStore<PermissionKitDbContext<string>>(db)
            .CreateAsync(new PermissionResource("order", new[] { P("order:all"), P("order:delete") }));
    }

    [Fact]
    public async Task A_write_that_loses_a_race_several_times_still_succeeds_with_the_default_attempts()
    {
        var (connection, db, saves) = Create();
        using var _ = connection; using var __ = db;
        await SeedAsync(db);
        var roles = new EfRolePermissionStore<PermissionKitDbContext<string>>(db);

        saves.FailuresLeft = 4; // the default is 5 attempts
        await Uow(db, null).ExecuteAsync(ct => roles.SetPermissionsAsync("admin", new[] { P("order:all") }, ct));

        Assert.Equal(new[] { P("order:all") }, await roles.GetPermissionsAsync("admin"));
    }

    [Fact]
    public async Task The_last_failure_is_thrown_when_every_attempt_loses()
    {
        var (connection, db, saves) = Create();
        using var _ = connection; using var __ = db;
        await SeedAsync(db);
        var roles = new EfRolePermissionStore<PermissionKitDbContext<string>>(db);

        saves.FailuresLeft = 100;
        saves.Saves = 0;
        await Assert.ThrowsAsync<DbUpdateException>(() =>
            Uow(db, 3).ExecuteAsync(ct => roles.SetPermissionsAsync("admin", new[] { P("order:all") }, ct)));

        Assert.Equal(3, saves.Saves);
        saves.FailuresLeft = 0;
        Assert.Empty(await roles.GetPermissionsAsync("admin"));
    }

    [Fact]
    public async Task One_attempt_disables_retrying()
    {
        var (connection, db, saves) = Create();
        using var _ = connection; using var __ = db;
        await SeedAsync(db);
        var users = new EfUserPermissionStore<PermissionKitDbContext<string>, string>(db);

        saves.FailuresLeft = 1;
        saves.Saves = 0;
        await Assert.ThrowsAsync<DbUpdateException>(() =>
            Uow(db, 1).ExecuteAsync(ct => users.SetPermissionsAsync("u1", new[] { P("order:all") }, ct)));
        Assert.Equal(1, saves.Saves);
    }

    [Fact]
    public async Task A_caller_owned_transaction_is_not_retried()
    {
        var (connection, db, saves) = Create();
        using var _ = connection; using var __ = db;
        await SeedAsync(db);
        var roles = new EfRolePermissionStore<PermissionKitDbContext<string>>(db);

        await using var transaction = await db.Database.BeginTransactionAsync();
        saves.FailuresLeft = 1;
        saves.Saves = 0;
        await Assert.ThrowsAsync<DbUpdateException>(() =>
            Uow(db, null).ExecuteAsync(ct => roles.SetPermissionsAsync("admin", new[] { P("order:all") }, ct)));
        Assert.Equal(1, saves.Saves);
    }
}
