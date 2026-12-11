namespace PermissionKit.EntityFrameworkCore;

public sealed class PermissionKitTableNames
{
    public string Resources { get; set; } = "PkResources";
    public string ResourcePermissions { get; set; } = "PkResourcePermissions";
    public string RolePermissions { get; set; } = "PkRolePermissions";
    public string UserPermissions { get; set; } = "PkUserPermissions";
    public string DefaultPermissions { get; set; } = "PkDefaultPermissions";
}

/// <summary>Shapes the EF model. Only used by <c>ApplyPermissionKitConfiguration</c>; the stores do not need it.</summary>
public sealed class PermissionKitEfOptions
{
    public string? Schema { get; set; }
    public PermissionKitTableNames TableNames { get; } = new();
    /// <summary>Max length of a role key (a role id or name, whatever the host passes).</summary>
    public int RoleKeyMaxLength { get; set; } = 450;
    /// <summary>Max length of the user key column. Only applied when the user key is a string.</summary>
    public int UserKeyMaxLength { get; set; } = 450;
}

/// <summary>How the EF unit of work reacts when a concurrent writer wins a race.</summary>
public sealed class PermissionKitEfWriteOptions
{
    /// <summary>
    /// Total tries for one write (a role, user, default or resource change) that fails with a <c>DbUpdateException</c>, such
    /// as a unique-index or concurrency conflict with another writer. 1 disables retrying. Default 5.
    /// </summary>
    public int MaxAttempts { get; set; } = 5;
}
