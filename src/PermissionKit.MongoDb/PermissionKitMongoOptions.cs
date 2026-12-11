namespace PermissionKit.MongoDb;

/// <summary>Collection names and limits for the MongoDB stores.</summary>
public sealed class PermissionKitMongoOptions
{
    /// <summary>Collection holding resources and their declared permissions.</summary>
    public string ResourcesCollection { get; set; } = "pk_resources";

    /// <summary>Collection holding one document per role.</summary>
    public string RolePermissionsCollection { get; set; } = "pk_role_permissions";

    /// <summary>Collection holding one document per user.</summary>
    public string UserPermissionsCollection { get; set; } = "pk_user_permissions";

    /// <summary>Collection holding the single document of default permissions.</summary>
    public string DefaultPermissionsCollection { get; set; } = "pk_default_permissions";

    /// <summary>
    /// Most permissions one resource, role, user or the default set may hold. A document is limited to 16 MB by MongoDB;
    /// the default stays far below that. Larger sets are rejected with a <c>PermissionValidationException</c>.
    /// </summary>
    public int MaxPermissionsPerDocument { get; set; } = 50_000;

    /// <summary>Create the indexes when the application starts (see <see cref="PermissionKitMongoInitializer"/>).</summary>
    public bool EnsureIndexesOnStartup { get; set; }
}
