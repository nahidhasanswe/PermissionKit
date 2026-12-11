using System.Collections.Generic;

namespace PermissionKit.Abstractions;

/// <summary>A named resource and the permissions that can be granted on it.</summary>
public sealed class PermissionResource
{
    public PermissionResource(string name, IReadOnlyCollection<Permission> permissions)
    {
        Name = name;
        Permissions = permissions;
    }

    public string Name { get; }
    public IReadOnlyCollection<Permission> Permissions { get; }
}
