using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Driver;
using PermissionKit.Abstractions;
using PermissionKit.MongoDb.Documents;

namespace PermissionKit.MongoDb;

/// <summary>The user key is the document id, so it can be any type the MongoDB driver can serialize (string, int, long, Guid, ObjectId).</summary>
public sealed class MongoUserPermissionStore<TUserKey> : IUserPermissionStore<TUserKey> where TUserKey : notnull
{
    private readonly MongoCollections _db;
    private readonly MongoSessionAccessor _session;

    public MongoUserPermissionStore(MongoCollections db, MongoSessionAccessor session)
    {
        _db = db;
        _session = session;
    }

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(TUserKey userId, CancellationToken ct = default) =>
        GrantWriter.GetAsync(_db.Users<TUserKey>(), _session.Session, userId, ct);

    public Task SetPermissionsAsync(TUserKey userId, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        GrantWriter.SetAsync(_db, _db.Users<TUserKey>(), _session.Session, userId, permissions, ct);

    public Task RemoveAsync(TUserKey userId, CancellationToken ct = default) =>
        _db.Users<TUserKey>().DeleteAsync(_session.Session, Builders<GrantDoc<TUserKey>>.Filter.Eq(d => d.Id, userId), ct);
}
