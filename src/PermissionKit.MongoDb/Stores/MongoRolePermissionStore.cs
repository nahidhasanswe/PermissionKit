using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Driver;
using PermissionKit.Abstractions;
using PermissionKit.MongoDb.Documents;

namespace PermissionKit.MongoDb;

/// <summary>Role keys are compared exactly (case-sensitive), like the other stores.</summary>
public sealed class MongoRolePermissionStore : IRolePermissionStore
{
    private readonly MongoCollections _db;
    private readonly MongoSessionAccessor _session;

    public MongoRolePermissionStore(MongoCollections db, MongoSessionAccessor session)
    {
        _db = db;
        _session = session;
    }

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(string roleKey, CancellationToken ct = default) =>
        GrantWriter.GetAsync(_db.Roles, _session.Session, roleKey, ct);

    public async Task<IReadOnlyCollection<RolePermissions>> GetPermissionsAsync(IEnumerable<string> roleKeys, CancellationToken ct = default)
    {
        var result = new List<RolePermissions>();
        foreach (var chunk in roleKeys.Distinct().Chunk(1000))
        {
            var docs = await _db.Roles.ListAsync(_session.Session, Builders<GrantDoc<string>>.Filter.In(d => d.Id, chunk), ct).ConfigureAwait(false);
            result.AddRange(docs.Select(d => new RolePermissions(d.Id, GrantWriter.ToPermissions(d.Keys).ToList())));
        }
        return result;
    }

    public Task SetPermissionsAsync(string roleKey, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        GrantWriter.SetAsync(_db, _db.Roles, _session.Session, roleKey, permissions, ct);

    public Task RemoveRoleAsync(string roleKey, CancellationToken ct = default) =>
        _db.Roles.DeleteAsync(_session.Session, Builders<GrantDoc<string>>.Filter.Eq(d => d.Id, roleKey), ct);

    public async Task<IReadOnlyCollection<string>> ListRolesAsync(CancellationToken ct = default)
    {
        var docs = await _db.Roles.ListAsync(_session.Session, Builders<GrantDoc<string>>.Filter.Empty, ct).ConfigureAwait(false);
        return docs.Select(d => d.Id).OrderBy(k => k, StringComparer.Ordinal).ToList();
    }
}
