using System;
using System.Collections.Generic;

namespace PermissionKit.EntityFrameworkCore;

/// <summary>A named resource, e.g. <c>order</c>.</summary>
public class PkResource
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>Lower-cased <see cref="Name"/>; unique, so lookups behave the same on every database collation.</summary>
    public string NormalizedName { get; set; } = string.Empty;
    /// <summary>Optimistic-concurrency token, regenerated on every update (provider-neutral, unlike rowversion).</summary>
    public Guid ConcurrencyStamp { get; set; }
    public List<PkResourcePermission> Permissions { get; set; } = new();
}

/// <summary>One grantable permission of a resource: action plus optional scope.</summary>
public class PkResourcePermission
{
    public Guid Id { get; set; }
    public Guid ResourceId { get; set; }
    public PkResource Resource { get; set; } = null!;
    public string Action { get; set; } = string.Empty;
    /// <summary>Empty string means "no scope" (keeps the unique index well-defined on every database).</summary>
    public string Scope { get; set; } = string.Empty;
    /// <summary>Lower-cased <c>resource:action.scope</c>; unique.</summary>
    public string NormalizedKey { get; set; } = string.Empty;
}

/// <summary>Grants a permission to a role. <see cref="RoleKey"/> is the host's role id or name; there is no FK to a role table.</summary>
public class PkRolePermission
{
    public Guid Id { get; set; }
    public string RoleKey { get; set; } = string.Empty;
    public Guid PermissionId { get; set; }
    public PkResourcePermission Permission { get; set; } = null!;
}

/// <summary>Grants a permission directly to a user. There is no FK to a user table.</summary>
public class PkUserPermission<TUserKey>
{
    public Guid Id { get; set; }
    public TUserKey UserId { get; set; } = default!;
    public Guid PermissionId { get; set; }
    public PkResourcePermission Permission { get; set; } = null!;
}

/// <summary>Grants a permission to everyone, including anonymous callers.</summary>
public class PkDefaultPermission
{
    public Guid Id { get; set; }
    public Guid PermissionId { get; set; }
    public PkResourcePermission Permission { get; set; } = null!;
}
