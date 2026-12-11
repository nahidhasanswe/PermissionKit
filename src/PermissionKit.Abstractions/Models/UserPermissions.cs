using System.Collections.Generic;

namespace PermissionKit.Abstractions;

/// <summary>Permissions granted directly to a user.</summary>
public sealed class UserPermissions<TUserKey>
{
    public UserPermissions(TUserKey userId, IReadOnlyCollection<Permission> permissions)
    {
        UserId = userId;
        Permissions = permissions;
    }

    public TUserKey UserId { get; }
    public IReadOnlyCollection<Permission> Permissions { get; }
}
