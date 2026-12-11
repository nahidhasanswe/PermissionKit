using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit.MongoDb;

public sealed class MongoDefaultPermissionStore : IDefaultPermissionStore
{
    private const string DocumentId = "default";
    private readonly MongoCollections _db;
    private readonly MongoSessionAccessor _session;

    public MongoDefaultPermissionStore(MongoCollections db, MongoSessionAccessor session)
    {
        _db = db;
        _session = session;
    }

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(CancellationToken ct = default) =>
        GrantWriter.GetAsync(_db.Defaults, _session.Session, DocumentId, ct);

    public Task SetPermissionsAsync(IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        GrantWriter.SetAsync(_db, _db.Defaults, _session.Session, DocumentId, permissions, ct);
}
