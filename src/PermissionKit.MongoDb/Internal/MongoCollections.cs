using System;
using System.Linq;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using PermissionKit.MongoDb.Documents;

namespace PermissionKit.MongoDb;

/// <summary>The collections the stores share, so a resource change can reach every grant.</summary>
public sealed class MongoCollections
{
    private readonly IMongoDatabase _db;

    public MongoCollections(IMongoDatabase db, IOptions<PermissionKitMongoOptions> options)
    {
        _db = db;
        Options = options.Value;
    }

    public PermissionKitMongoOptions Options { get; }

    internal IMongoCollection<ResourceDoc> Resources => _db.GetCollection<ResourceDoc>(Options.ResourcesCollection);
    internal IMongoCollection<GrantDoc<string>> Roles => _db.GetCollection<GrantDoc<string>>(Options.RolePermissionsCollection);
    internal IMongoCollection<GrantDoc<string>> Defaults => _db.GetCollection<GrantDoc<string>>(Options.DefaultPermissionsCollection);
    internal IMongoCollection<GrantDoc<TUserKey>> Users<TUserKey>()
    {
        MongoMappings.EnsureRegistered<TUserKey>();
        return _db.GetCollection<GrantDoc<TUserKey>>(Options.UserPermissionsCollection);
    }

    // Untyped views used to remove a permission from every grant without knowing the user-key type.
    internal IMongoCollection<BsonDocument> RolesRaw => _db.GetCollection<BsonDocument>(Options.RolePermissionsCollection);
    internal IMongoCollection<BsonDocument> UsersRaw => _db.GetCollection<BsonDocument>(Options.UserPermissionsCollection);
    internal IMongoCollection<BsonDocument> DefaultsRaw => _db.GetCollection<BsonDocument>(Options.DefaultPermissionsCollection);

    /// <summary>Removes the permissions (lower-cased keys) from every role, user and the default set; emptied roles and users disappear.</summary>
    internal async System.Threading.Tasks.Task RemoveGrantsAsync(
        IClientSessionHandle? session, System.Collections.Generic.IReadOnlyCollection<string> keys, System.Threading.CancellationToken ct)
    {
        if (keys.Count == 0) return;
        var filter = Builders<BsonDocument>.Filter.In("Keys", keys);
        var pull = new BsonDocument
        {
            { "$pull", new BsonDocument("Keys", new BsonDocument("$in", new BsonArray(keys))) },
            { "$inc", new BsonDocument("Version", 1L) },
        };
        foreach (var collection in new[] { RolesRaw, UsersRaw, DefaultsRaw })
        {
            await collection.UpdateManyAsync(session, filter, new BsonDocumentUpdateDefinition<BsonDocument>(pull), ct).ConfigureAwait(false);
        }
        var empty = Builders<BsonDocument>.Filter.Size("Keys", 0);
        await RolesRaw.DeleteAsync(session, empty, ct).ConfigureAwait(false);
        await UsersRaw.DeleteAsync(session, empty, ct).ConfigureAwait(false);
        await DefaultsRaw.DeleteAsync(session, empty, ct).ConfigureAwait(false);
    }
}
