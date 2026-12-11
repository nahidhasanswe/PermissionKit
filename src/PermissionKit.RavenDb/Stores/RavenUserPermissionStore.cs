using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;
using PermissionKit.RavenDb.Documents;

namespace PermissionKit.RavenDb;

/// <summary>The user key becomes part of the document id through its invariant string form (string, int, long, Guid, ...).</summary>
public sealed class RavenUserPermissionStore<TUserKey> : IUserPermissionStore<TUserKey> where TUserKey : notnull
{
    private readonly RavenSessionAccessor _accessor;

    public RavenUserPermissionStore(RavenSessionAccessor accessor) => _accessor = accessor;

    private static string KeyText(TUserKey userId) => Convert.ToString(userId, CultureInfo.InvariantCulture) ?? string.Empty;

    public Task<IReadOnlyCollection<Permission>> GetPermissionsAsync(TUserKey userId, CancellationToken ct = default) =>
        Grants.GetAsync(_accessor, Ids.User(KeyText(userId)));

    public Task SetPermissionsAsync(TUserKey userId, IReadOnlyCollection<Permission> permissions, CancellationToken ct = default) =>
        Grants.SetAsync(_accessor, Ids.User(KeyText(userId)), KeyText(userId), permissions, ct);

    public Task RemoveAsync(TUserKey userId, CancellationToken ct = default) =>
        _accessor.WriteAsync(async w =>
        {
            var id = Ids.User(KeyText(userId));
            var doc = await w.Session.LoadAsync<PkGrant>(id, ct).ConfigureAwait(false);
            w.TouchedGrantIds.Add(id);
            if (doc is not null) w.Session.Delete(doc);
        }, ct);
}
