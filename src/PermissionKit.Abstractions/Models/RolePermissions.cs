using System.Collections.Generic;

namespace PermissionKit.Abstractions;

/// <summary>Permissions granted to a role. <see cref="RoleKey"/> is the host's role id or name.</summary>
public sealed class RolePermissions
{
    public RolePermissions(string roleKey, IReadOnlyCollection<Permission> permissions)
    {
        RoleKey = roleKey;
        Permissions = permissions;
    }

    public string RoleKey { get; }
    public IReadOnlyCollection<Permission> Permissions { get; }
}
