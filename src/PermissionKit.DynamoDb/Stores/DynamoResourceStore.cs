using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using PermissionKit.Abstractions;

namespace PermissionKit.DynamoDb;

/// <summary>
/// Resources and their declared permissions, one item per resource keyed by the lower-cased name. Removing a permission
/// (by update or delete) first removes it from every grant, then changes the resource, so a crash in between can leave
/// a permission that is still declared but never a grant of one that is not. Both steps are idempotent.
/// </summary>
public sealed class DynamoResourceStore : IResourceStore
{
    private readonly DynamoTables _db;

    public DynamoResourceStore(DynamoTables db) => _db = db;

    private static string Normalize(string name) => name.ToLowerInvariant();

    private static PermissionResource ToResource(Dictionary<string, AttributeValue> item) =>
        new(DynamoTables.S(item, DynamoTables.NameAttribute),
            GrantWriter.ToPermissions(item[DynamoTables.PermissionsAttribute].L.Select(v => v.S)).ToList());

    private Dictionary<string, AttributeValue> ToItem(PermissionResource resource, long version)
    {
        var distinct = new HashSet<Permission>(resource.Permissions).ToList();
        if (distinct.Count > _db.Options.MaxPermissionsPerItem)
            throw new PermissionValidationException(
                $"A resource can declare at most {_db.Options.MaxPermissionsPerItem} permissions.", distinct);
        var foreign = distinct.Where(p => !string.Equals(p.Resource, resource.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (foreign.Count > 0)
            throw new PermissionValidationException(
                $"Resource '{resource.Name}' can only declare its own permissions ('{resource.Name}:action').", foreign);
        return new Dictionary<string, AttributeValue>
        {
            [DynamoTables.IdAttribute] = DynamoTables.Str(Normalize(resource.Name)),
            [DynamoTables.NameAttribute] = DynamoTables.Str(resource.Name),
            [DynamoTables.PermissionsAttribute] = new AttributeValue { L = distinct.Select(p => DynamoTables.Str(p.ToString())).ToList() },
            [DynamoTables.VersionAttribute] = DynamoTables.N(version),
        };
    }

    public async Task<PermissionResource?> FindByNameAsync(string name, CancellationToken ct = default)
    {
        var item = await _db.GetAsync(_db.Resources, Normalize(name), ct).ConfigureAwait(false);
        return item is null ? null : ToResource(item);
    }

    public async Task<IReadOnlyList<PermissionResource>> ListAsync(string? search, int offset, int limit, CancellationToken ct = default)
    {
        List<Dictionary<string, AttributeValue>> items;
        if (string.IsNullOrWhiteSpace(search))
            items = await _db.ScanAsync(_db.Resources, ct).ConfigureAwait(false);
        else
            items = await _db.ScanAsync(_db.Resources, ct, "contains(#i, :s)",
                new Dictionary<string, AttributeValue> { [":s"] = DynamoTables.Str(Normalize(search)) },
                new Dictionary<string, string> { ["#i"] = DynamoTables.IdAttribute }).ConfigureAwait(false);
        return items.OrderBy(i => DynamoTables.S(i, DynamoTables.IdAttribute), StringComparer.Ordinal)
            .Skip(offset).Take(limit).Select(ToResource).ToList();
    }

    public async Task CreateAsync(PermissionResource resource, CancellationToken ct = default)
    {
        try
        {
            await _db.Client.PutItemAsync(new PutItemRequest
            {
                TableName = _db.Resources,
                Item = ToItem(resource, 1),
                ConditionExpression = "attribute_not_exists(#i)",
                ExpressionAttributeNames = new Dictionary<string, string> { ["#i"] = DynamoTables.IdAttribute },
            }, ct).ConfigureAwait(false);
        }
        catch (ConditionalCheckFailedException)
        {
            throw new InvalidOperationException($"Resource '{resource.Name}' already exists.");
        }
        catch (AmazonDynamoDBException e) when (GrantWriter.IsTooLarge(e))
        {
            throw GrantWriter.TooLarge(resource.Permissions);
        }
    }

    public async Task UpdateAsync(PermissionResource resource, CancellationToken ct = default)
    {
        var id = Normalize(resource.Name);
        for (var attempt = 0; attempt < DynamoTables.Attempts; attempt++)
        {
            var item = await _db.GetAsync(_db.Resources, id, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Resource '{resource.Name}' does not exist.");
            var currentPermissions = item[DynamoTables.PermissionsAttribute].L.Select(v => v.S).ToList();
            var version = DynamoTables.Version(item);
            var next = ToItem(resource, version + 1);
            var nextPermissions = next[DynamoTables.PermissionsAttribute].L.Select(v => v.S).ToList();
            if (DynamoTables.S(item, DynamoTables.NameAttribute) == resource.Name && currentPermissions.Count == nextPermissions.Count
                && !currentPermissions.Except(nextPermissions).Any())
                return; // nothing changed (same casing, same set)

            var removed = currentPermissions.Select(s => s.ToLowerInvariant()).Except(nextPermissions.Select(s => s.ToLowerInvariant())).ToList();
            await _db.RemoveGrantsAsync(removed, ct).ConfigureAwait(false);
            try
            {
                await _db.Client.PutItemAsync(new PutItemRequest
                {
                    TableName = _db.Resources,
                    Item = next,
                    ConditionExpression = "#v = :v",
                    ExpressionAttributeNames = new Dictionary<string, string> { ["#v"] = DynamoTables.VersionAttribute },
                    ExpressionAttributeValues = new Dictionary<string, AttributeValue> { [":v"] = DynamoTables.N(version) },
                }, ct).ConfigureAwait(false);
                return;
            }
            catch (ConditionalCheckFailedException)
            {
                await DynamoTables.BackoffAsync(attempt, ct).ConfigureAwait(false);
            }
            catch (AmazonDynamoDBException e) when (GrantWriter.IsTooLarge(e))
            {
                throw GrantWriter.TooLarge(resource.Permissions);
            }
        }
        throw new InvalidOperationException($"Resource '{resource.Name}' kept changing while it was being updated; try again.");
    }

    public async Task DeleteAsync(string name, CancellationToken ct = default)
    {
        var id = Normalize(name);
        var item = await _db.GetAsync(_db.Resources, id, ct).ConfigureAwait(false);
        if (item is null) return;
        await _db.RemoveGrantsAsync(item[DynamoTables.PermissionsAttribute].L.Select(v => v.S.ToLowerInvariant()).ToList(), ct).ConfigureAwait(false);
        await _db.DeleteAsync(_db.Resources, id, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyCollection<Permission>> FindPermissionsAsync(IEnumerable<Permission> permissions, CancellationToken ct = default)
    {
        var wanted = new HashSet<string>(permissions.Select(GrantWriter.Key));
        if (wanted.Count == 0) return Array.Empty<Permission>();
        return (await ResourceLookup.DeclaredKeysAsync(_db, wanted, ct).ConfigureAwait(false)).Values.ToList();
    }
}
