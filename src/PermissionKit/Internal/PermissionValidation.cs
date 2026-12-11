using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit;

internal static class PermissionValidation
{
    /// <summary>De-duplicates <paramref name="permissions"/> and throws if any is unknown to the resource store.</summary>
    public static async Task<IReadOnlyList<Permission>> EnsureExistAsync(
        IResourceStore resources, IEnumerable<Permission> permissions, CancellationToken ct)
    {
        var distinct = new HashSet<Permission>(permissions).ToList();
        if (distinct.Count == 0) return distinct;

        var found = new HashSet<Permission>(await resources.FindPermissionsAsync(distinct, ct).ConfigureAwait(false));
        var missing = distinct.Where(p => !found.Contains(p)).ToList();
        if (missing.Count > 0)
            throw new PermissionValidationException($"Unknown permissions: {string.Join(", ", missing)}.", missing);
        return distinct;
    }
}
