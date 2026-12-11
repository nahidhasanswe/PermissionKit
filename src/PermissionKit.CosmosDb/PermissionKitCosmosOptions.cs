namespace PermissionKit.CosmosDb;

/// <summary>Container name and limits for the Cosmos DB stores.</summary>
public sealed class PermissionKitCosmosOptions
{
    /// <summary>
    /// The single container holding every document type (partition key path <c>/pk</c>). Ignored when you pass your own
    /// container to <see cref="PermissionKitCosmosContext"/>.
    /// </summary>
    public string ContainerName { get; set; } = "permissionkit";

    /// <summary>
    /// Most permissions one resource, role, user or the default set may hold. A Cosmos item is limited to 2 MB; the default
    /// (10 000, roughly 0.6 MB for a resource) keeps well below that. Larger sets are rejected with a
    /// <c>PermissionValidationException</c>. Raising it far above about 20 000 risks the item limit.
    /// </summary>
    public int MaxPermissionsPerDocument { get; set; } = 10_000;

    /// <summary>Provisioned RU/s used when <c>EnsureContainersAsync</c> creates the container; null uses the account default (or serverless).</summary>
    public int? ContainerThroughput { get; set; }

    /// <summary>Create the container when the application starts (see <see cref="PermissionKitCosmosInitializer"/>).</summary>
    public bool EnsureContainersOnStartup { get; set; }
}
