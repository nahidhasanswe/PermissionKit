namespace PermissionKit.RavenDb;

/// <summary>
/// Limits for the RavenDB stores. Documents live in the collections <c>PkResources</c> and <c>PkGrants</c> of the
/// database the supplied <c>IDocumentStore</c> points at.
/// </summary>
public sealed class PermissionKitRavenOptions
{
    /// <summary>
    /// Most permissions one resource, role, user or the default set may hold. Larger sets are rejected with a
    /// <c>PermissionValidationException</c>.
    /// </summary>
    public int MaxPermissionsPerDocument { get; set; } = 50_000;

    /// <summary>How often a write is attempted again after another writer changed the same document first.</summary>
    public int MaxConcurrencyRetries { get; set; } = 10;

    /// <summary>Deploy the <c>PkGrants/ByKeys</c> index when the application starts (see <see cref="PermissionKitRavenInitializer"/>).</summary>
    public bool EnsureIndexesOnStartup { get; set; }
}
