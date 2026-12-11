namespace PermissionKit.DynamoDb;

/// <summary>Table names and limits for the DynamoDB stores.</summary>
public sealed class PermissionKitDynamoDbOptions
{
    /// <summary>Prepended to every table name below (useful to share an account between environments).</summary>
    public string TablePrefix { get; set; } = "";

    /// <summary>Table holding resources and their declared permissions.</summary>
    public string ResourcesTable { get; set; } = "pk_resources";

    /// <summary>Table holding one item per role.</summary>
    public string RolePermissionsTable { get; set; } = "pk_role_permissions";

    /// <summary>Table holding one item per user.</summary>
    public string UserPermissionsTable { get; set; } = "pk_user_permissions";

    /// <summary>Table holding the single item of default permissions.</summary>
    public string DefaultPermissionsTable { get; set; } = "pk_default_permissions";

    /// <summary>
    /// Most permissions one resource, role, user or the default set may hold. DynamoDB limits an item to 400 KB and each
    /// set lives in one item, so this must stay below what fits (about 8 000 permissions of 40 characters). Larger sets are
    /// rejected with a <c>PermissionValidationException</c>; so is an item DynamoDB itself reports as too large.
    /// </summary>
    public int MaxPermissionsPerItem { get; set; } = 10_000;

    /// <summary>Create the tables when the application starts (see <see cref="PermissionKitDynamoDbInitializer"/>).</summary>
    public bool EnsureTablesOnStartup { get; set; }
}
