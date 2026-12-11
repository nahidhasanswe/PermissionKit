using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using PermissionKit.MongoDb.Documents;

namespace PermissionKit.MongoDb;

/// <summary>
/// MongoDB has no migrations: this creates the indexes the stores rely on. It is safe to run repeatedly. Run it from a
/// deployment step, or set <see cref="PermissionKitMongoOptions.EnsureIndexesOnStartup"/>.
/// </summary>
public static class PermissionKitMongoInitializer
{
    public static async Task EnsureIndexesAsync(MongoCollections db, CancellationToken ct = default)
    {
        // _id already makes names, roles, users and the default document unique. These serve lookups and grant removal.
        await db.Resources.Indexes.CreateOneAsync(
            new CreateIndexModel<ResourceDoc>(Builders<ResourceDoc>.IndexKeys.Ascending(r => r.Keys)), cancellationToken: ct).ConfigureAwait(false);
        await db.RolesRaw.Indexes.CreateOneAsync(
            new CreateIndexModel<MongoDB.Bson.BsonDocument>(Builders<MongoDB.Bson.BsonDocument>.IndexKeys.Ascending("Keys")), cancellationToken: ct).ConfigureAwait(false);
        await db.UsersRaw.Indexes.CreateOneAsync(
            new CreateIndexModel<MongoDB.Bson.BsonDocument>(Builders<MongoDB.Bson.BsonDocument>.IndexKeys.Ascending("Keys")), cancellationToken: ct).ConfigureAwait(false);
    }
}

internal sealed class MongoIndexInitializer : IHostedService
{
    private readonly MongoCollections _db;

    public MongoIndexInitializer(MongoCollections db) => _db = db;

    public Task StartAsync(CancellationToken ct) => PermissionKitMongoInitializer.EnsureIndexesAsync(_db, ct);

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
