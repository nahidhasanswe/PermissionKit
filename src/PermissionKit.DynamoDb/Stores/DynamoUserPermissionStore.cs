using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit.DynamoDb;

/// <summary>The user key is stored as its invariant string (string, int, long, Guid and any type with a stable <c>ToString</c>).</summary>
public sealed class DynamoUserPermissionStore<TUserKey> : IUserPermissionStore<TUserKey> where TUserKey : notnull
{
    private readonly DynamoTables _db;

    public DynamoUserPermissionStore(DynamoTables db) => _db = db;

    private static string Id(TUserKey key) =>
        key is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : key.ToString()!;

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(TUserKey userId, CancellationToken ct = default) =>
        GrantWriter.GetAsync(_db, _db.Users, Id(userId), ct);

    public Task SetPermissionsAsync(TUserKey userId, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        GrantWriter.SetAsync(_db, _db.Users, Id(userId), permissions, ct);

    public Task RemoveAsync(TUserKey userId, CancellationToken ct = default) => _db.DeleteAsync(_db.Users, Id(userId), ct);
}
