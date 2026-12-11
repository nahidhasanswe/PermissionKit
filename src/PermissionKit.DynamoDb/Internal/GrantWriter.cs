using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using PermissionKit.Abstractions;

namespace PermissionKit.DynamoDb;

/// <summary>Reads and replaces the permission set of one grant item (role, user or default) with optimistic concurrency.</summary>
internal static class GrantWriter
{
    public static string Key(Permission p) => p.ToString().ToLowerInvariant();

    public static IReadOnlyCollection<Permission> ToPermissions(IEnumerable<string> keys) =>
        keys.Select(k => Permission.TryParse(k, out var p) ? p : null).OfType<Permission>().ToList();

    public static IEnumerable<string> KeysOf(Dictionary<string, AttributeValue> item) =>
        item.TryGetValue(DynamoTables.GrantsAttribute, out var v) && v.SS is { } ss ? ss : Enumerable.Empty<string>();

    public static async Task<IReadOnlyCollection<Permission>> GetAsync(DynamoTables db, string table, string id, CancellationToken ct)
    {
        var item = await db.GetAsync(table, id, ct).ConfigureAwait(false);
        return item is null ? Array.Empty<Permission>() : ToPermissions(KeysOf(item));
    }

    public static async Task SetAsync(
        DynamoTables db, string table, string id, IReadOnlyCollection<Permission> permissions, CancellationToken ct)
    {
        var keys = permissions.Select(Key).Distinct().ToList();
        if (keys.Count > db.Options.MaxPermissionsPerItem)
            throw new PermissionValidationException(
                $"At most {db.Options.MaxPermissionsPerItem} permissions can be granted to one role, user or the default set.", permissions);
        await EnsureDeclaredAsync(db, keys, permissions, ct).ConfigureAwait(false);

        for (var attempt = 0; attempt < DynamoTables.Attempts; attempt++)
        {
            var current = await db.GetAsync(table, id, ct).ConfigureAwait(false);
            if (keys.Count == 0)
            {
                if (current is not null) await db.DeleteAsync(table, id, ct).ConfigureAwait(false);
                return;
            }
            long version = 0;
            if (current is not null)
            {
                var existing = KeysOf(current).ToList();
                if (existing.Count == keys.Count && !existing.Except(keys).Any()) return; // nothing changed
                version = DynamoTables.Version(current);
            }
            try
            {
                await db.PutGrantsAsync(table, id, keys, version, ct).ConfigureAwait(false);
                return;
            }
            catch (ConditionalCheckFailedException)
            {
                await DynamoTables.BackoffAsync(attempt, ct).ConfigureAwait(false); // somebody else wrote first: re-read
            }
            catch (AmazonDynamoDBException e) when (IsTooLarge(e))
            {
                throw TooLarge(permissions);
            }
        }
        throw new InvalidOperationException("The permissions kept changing while they were being updated; try again.");
    }

    public static bool IsTooLarge(AmazonDynamoDBException e) =>
        e.Message.Contains("Item size", StringComparison.OrdinalIgnoreCase) && e.Message.Contains("exceed", StringComparison.OrdinalIgnoreCase);

    public static PermissionValidationException TooLarge(IReadOnlyCollection<Permission> permissions) =>
        new("The permissions do not fit in one DynamoDB item (400 KB). Grant fewer permissions, or lower MaxPermissionsPerItem.", permissions);

    private static async Task EnsureDeclaredAsync(
        DynamoTables db, List<string> keys, IReadOnlyCollection<Permission> permissions, CancellationToken ct)
    {
        if (keys.Count == 0) return;
        var known = await ResourceLookup.DeclaredKeysAsync(db, keys, ct).ConfigureAwait(false);
        var unknown = permissions.Where(p => !known.ContainsKey(Key(p))).Distinct().ToList();
        if (unknown.Count > 0)
            throw new InvalidOperationException(
                $"Unknown permissions: {string.Join(", ", unknown)}. Create their resource first (the managers validate this for you).");
    }
}

internal static class ResourceLookup
{
    /// <summary>
    /// Of the given lower-cased keys, those some resource declares, mapped to the declared permission. A permission always
    /// belongs to the resource named by its first segment, so this reads only those resource items (no index needed).
    /// </summary>
    public static async Task<Dictionary<string, Permission>> DeclaredKeysAsync(
        DynamoTables db, IEnumerable<string> keys, CancellationToken ct)
    {
        var wanted = new HashSet<string>(keys);
        var resourceIds = wanted.Select(k => k.Substring(0, k.IndexOf(Permission.ResourceSeparator))).Distinct().ToList();
        var found = new Dictionary<string, Permission>();
        foreach (var item in await db.BatchGetAsync(db.Resources, resourceIds, ct).ConfigureAwait(false))
            foreach (var declared in GrantWriter.ToPermissions(item[DynamoTables.PermissionsAttribute].L.Select(v => v.S)))
            {
                var key = GrantWriter.Key(declared);
                if (wanted.Contains(key)) found[key] = declared;
            }
        return found;
    }
}
