using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit.CosmosDb;

/// <summary>
/// One item per user in its own logical partition (<c>u|key</c>). The key is written with its invariant text form, so
/// string, int, long and Guid keys all work (Guids as lower-case "D" text).
/// </summary>
public sealed class CosmosUserPermissionStore<TUserKey> : IUserPermissionStore<TUserKey> where TUserKey : notnull
{
    private readonly PermissionKitCosmosContext _db;

    public CosmosUserPermissionStore(PermissionKitCosmosContext db) => _db = db;

    private static string Pk(TUserKey userId) =>
        PermissionKitCosmosContext.UserPk(Convert.ToString(userId, CultureInfo.InvariantCulture)!);

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(TUserKey userId, CancellationToken ct = default) =>
        GrantWriter.GetAsync(_db, Pk(userId), ct);

    public Task SetPermissionsAsync(TUserKey userId, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        GrantWriter.SetAsync(_db, Pk(userId), DocTypes.User, null, permissions, ct);

    public Task RemoveAsync(TUserKey userId, CancellationToken ct = default) =>
        _db.DeleteAsync(PermissionKitCosmosContext.GrantId, Pk(userId), null, ct);
}
