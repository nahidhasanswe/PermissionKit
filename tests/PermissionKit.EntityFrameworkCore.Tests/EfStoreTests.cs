using System;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PermissionKit.Abstractions;
using PermissionKit.Tests;

namespace PermissionKit.EntityFrameworkCore.Tests;

internal static class Sqlite
{
    public static (SqliteConnection Connection, PermissionKitDbContext<TUserKey> Db) Create<TUserKey>(PermissionKitEfOptions? options = null)
        where TUserKey : notnull
    {
        // An in-memory SQLite database lives only as long as its connection, so keep it open.
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var db = new PermissionKitDbContext<TUserKey>(
            new DbContextOptionsBuilder<PermissionKitDbContext<TUserKey>>().UseSqlite(connection).Options, options);
        db.Database.EnsureCreated();
        return (connection, db);
    }
}

/// <summary>Runs the shared store contract against the EF stores on SQLite.</summary>
public sealed class EfStoreTests : StoreConformanceTests, IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly PermissionKitDbContext<string> _db;

    public EfStoreTests()
    {
        (_connection, _db) = Sqlite.Create<string>();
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

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }
}
