using System;
using System.Collections.Generic;
using System.Linq;

namespace PermissionKit.Abstractions;

/// <summary>The effective permissions of a user (or of an anonymous caller when <see cref="UserId"/> is null).</summary>
public sealed class PolicyResult<TUserKey>
{
    private readonly HashSet<Permission> _lookup;

    public PolicyResult(
        TUserKey? userId, IReadOnlyCollection<string> roles, IReadOnlyCollection<Permission> permissions, bool isAnonymous = false)
    {
        IsAnonymous = isAnonymous;
        UserId = userId;
        Roles = roles;
        Permissions = permissions;
        _lookup = new HashSet<Permission>(permissions);
    }

    /// <summary>True for callers without a user key. <see cref="UserId"/> is then <c>default</c> (0 or an empty Guid for value-type keys), not null.</summary>
    public bool IsAnonymous { get; }

    public TUserKey? UserId { get; }
    public IReadOnlyCollection<string> Roles { get; }
    public IReadOnlyCollection<Permission> Permissions { get; }

    public bool HasPermission(Permission permission) => _lookup.Contains(permission);

    /// <summary>True if any of the given permission strings is granted. Unparseable strings are ignored.</summary>
    public bool HasAnyPermission(params string[] permissions) =>
        permissions.Any(p => Permission.TryParse(p, out var parsed) && _lookup.Contains(parsed));
}
