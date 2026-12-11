using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Microsoft.Extensions.Options;

namespace PermissionKit.DynamoDb;

/// <summary>
/// The client, the resolved table names and the small helpers every store shares. Deliberately not <see cref="IDisposable"/>:
/// the client belongs to the host.
/// </summary>
public sealed class DynamoTables
{
    internal const string IdAttribute = "Id";
    internal const string NameAttribute = "Name";
    internal const string PermissionsAttribute = "Perms";
    internal const string GrantsAttribute = "Grants";
    internal const string VersionAttribute = "Ver";
    internal const int Attempts = 10;

    public DynamoTables(IAmazonDynamoDB client, IOptions<PermissionKitDynamoDbOptions> options)
    {
        Client = client;
        Options = options.Value;
        Resources = Options.TablePrefix + Options.ResourcesTable;
        Roles = Options.TablePrefix + Options.RolePermissionsTable;
        Users = Options.TablePrefix + Options.UserPermissionsTable;
        Defaults = Options.TablePrefix + Options.DefaultPermissionsTable;
    }

    public IAmazonDynamoDB Client { get; }
    public PermissionKitDynamoDbOptions Options { get; }
    public string Resources { get; }
    public string Roles { get; }
    public string Users { get; }
    public string Defaults { get; }

    internal IEnumerable<string> All => new[] { Resources, Roles, Users, Defaults };

    internal static string S(Dictionary<string, AttributeValue> item, string name) => item[name].S;
    internal static long Version(Dictionary<string, AttributeValue> item) => long.Parse(item[VersionAttribute].N, CultureInfo.InvariantCulture);
    internal static AttributeValue N(long value) => new() { N = value.ToString(CultureInfo.InvariantCulture) };
    internal static AttributeValue Str(string value) => new() { S = value };

    internal static bool IsConditionFailure(Exception e) => e is ConditionalCheckFailedException;

    /// <summary>Retries the DynamoDB-side hiccups the SDK does not (unprocessed batch keys) with a short, growing pause.</summary>
    internal static Task BackoffAsync(int attempt, CancellationToken ct) =>
        Task.Delay(Math.Min(5 * (attempt + 1), 100) + Random.Shared.Next(0, 10), ct);

    internal async Task<Dictionary<string, AttributeValue>?> GetAsync(string table, string id, CancellationToken ct)
    {
        var response = await Client.GetItemAsync(new GetItemRequest
        {
            TableName = table,
            Key = new Dictionary<string, AttributeValue> { [IdAttribute] = Str(id) },
            ConsistentRead = true,
        }, ct).ConfigureAwait(false);
        return response.IsItemSet ? response.Item : null;
    }

    /// <summary>Reads items by id, 100 per call, retrying keys DynamoDB did not process.</summary>
    internal async Task<List<Dictionary<string, AttributeValue>>> BatchGetAsync(string table, IEnumerable<string> ids, CancellationToken ct)
    {
        var result = new List<Dictionary<string, AttributeValue>>();
        foreach (var chunk in Chunk(ids, 100))
        {
            var request = new Dictionary<string, KeysAndAttributes>
            {
                [table] = new KeysAndAttributes
                {
                    ConsistentRead = true,
                    Keys = chunk.ConvertAll(id => new Dictionary<string, AttributeValue> { [IdAttribute] = Str(id) }),
                },
            };
            for (var attempt = 0; request.Count > 0; attempt++)
            {
                if (attempt > 0) await BackoffAsync(attempt, ct).ConfigureAwait(false);
                var response = await Client.BatchGetItemAsync(new BatchGetItemRequest { RequestItems = request }, ct).ConfigureAwait(false);
                if (response.Responses is not null && response.Responses.TryGetValue(table, out var items)) result.AddRange(items);
                request = response.UnprocessedKeys ?? new Dictionary<string, KeysAndAttributes>();
            }
        }
        return result;
    }

    /// <summary>Scans a whole table (consistent), following pages.</summary>
    internal async Task<List<Dictionary<string, AttributeValue>>> ScanAsync(
        string table, CancellationToken ct, string? filter = null, Dictionary<string, AttributeValue>? values = null,
        Dictionary<string, string>? names = null, string? projection = null)
    {
        var result = new List<Dictionary<string, AttributeValue>>();
        Dictionary<string, AttributeValue>? start = null;
        do
        {
            var request = new ScanRequest { TableName = table, ConsistentRead = true, ExclusiveStartKey = start };
            if (filter is not null) request.FilterExpression = filter;
            if (values is { Count: > 0 }) request.ExpressionAttributeValues = values;
            if (names is { Count: > 0 }) request.ExpressionAttributeNames = names;
            if (projection is not null) request.ProjectionExpression = projection;
            var page = await Client.ScanAsync(request, ct).ConfigureAwait(false);
            result.AddRange(page.Items);
            start = page.LastEvaluatedKey is { Count: > 0 } ? page.LastEvaluatedKey : null;
        } while (start is not null);
        return result;
    }

    internal Task DeleteAsync(string table, string id, CancellationToken ct) =>
        Client.DeleteItemAsync(new DeleteItemRequest
        {
            TableName = table,
            Key = new Dictionary<string, AttributeValue> { [IdAttribute] = Str(id) },
        }, ct);

    /// <summary>
    /// Removes the given lower-cased keys from every role, user and default item holding them. One optimistic
    /// read-modify-write per item; an item left empty is deleted. Idempotent. Cost: a scan of the three grant tables.
    /// </summary>
    internal async Task RemoveGrantsAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        if (keys.Count == 0) return;
        foreach (var table in new[] { Roles, Users, Defaults })
            foreach (var chunk in Chunk(keys, 50))
            {
                var values = new Dictionary<string, AttributeValue>();
                var clauses = new List<string>();
                for (var i = 0; i < chunk.Count; i++)
                {
                    values[":k" + i] = Str(chunk[i]);
                    clauses.Add($"contains(#g, :k{i})");
                }
                var hits = await ScanAsync(table, ct, string.Join(" OR ", clauses), values,
                    new Dictionary<string, string> { ["#g"] = GrantsAttribute }).ConfigureAwait(false);
                foreach (var hit in hits)
                    await RemoveFromItemAsync(table, S(hit, IdAttribute), chunk, ct).ConfigureAwait(false);
            }
    }

    private async Task RemoveFromItemAsync(string table, string id, List<string> keys, CancellationToken ct)
    {
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var current = await GetAsync(table, id, ct).ConfigureAwait(false);
            if (current is null) return;
            var remaining = new List<string>(current[GrantsAttribute].SS);
            if (remaining.RemoveAll(keys.Contains) == 0) return;
            try
            {
                if (remaining.Count == 0)
                    await Client.DeleteItemAsync(new DeleteItemRequest
                    {
                        TableName = table,
                        Key = new Dictionary<string, AttributeValue> { [IdAttribute] = Str(id) },
                        ConditionExpression = "#v = :v",
                        ExpressionAttributeNames = new Dictionary<string, string> { ["#v"] = VersionAttribute },
                        ExpressionAttributeValues = new Dictionary<string, AttributeValue> { [":v"] = N(Version(current)) },
                    }, ct).ConfigureAwait(false);
                else
                    await PutGrantsAsync(table, id, remaining, Version(current), ct).ConfigureAwait(false);
                return;
            }
            catch (ConditionalCheckFailedException)
            {
                await BackoffAsync(attempt, ct).ConfigureAwait(false);
            }
        }
        throw new InvalidOperationException("The permissions kept changing while they were being updated; try again.");
    }

    /// <summary>
    /// Writes a grant item that is expected to be at <paramref name="expectedVersion"/> (0 = must not exist yet).
    /// Throws <see cref="ConditionalCheckFailedException"/> when somebody else got there first.
    /// </summary>
    internal Task PutGrantsAsync(string table, string id, List<string> keys, long expectedVersion, CancellationToken ct)
    {
        var request = new PutItemRequest
        {
            TableName = table,
            Item = new Dictionary<string, AttributeValue>
            {
                [IdAttribute] = Str(id),
                [GrantsAttribute] = new AttributeValue { SS = keys },
                [VersionAttribute] = N(expectedVersion + 1),
            },
        };
        if (expectedVersion == 0)
            request.ConditionExpression = "attribute_not_exists(#i)";
        else
        {
            request.ConditionExpression = "#v = :v";
            request.ExpressionAttributeValues = new Dictionary<string, AttributeValue> { [":v"] = N(expectedVersion) };
        }
        request.ExpressionAttributeNames = expectedVersion == 0
            ? new Dictionary<string, string> { ["#i"] = IdAttribute }
            : new Dictionary<string, string> { ["#v"] = VersionAttribute };
        return Client.PutItemAsync(request, ct);
    }

    internal static List<List<T>> Chunk<T>(IEnumerable<T> source, int size)
    {
        var chunks = new List<List<T>>();
        List<T>? current = null;
        foreach (var item in source)
        {
            if (current is null || current.Count == size) chunks.Add(current = new List<T>(size));
            current.Add(item);
        }
        return chunks;
    }
}
