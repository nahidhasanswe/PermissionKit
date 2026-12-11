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
