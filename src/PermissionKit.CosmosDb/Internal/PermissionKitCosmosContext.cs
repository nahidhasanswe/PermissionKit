using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Options;

namespace PermissionKit.CosmosDb;

/// <summary>
/// The shared container plus the few primitives the stores need. Everything goes through the stream APIs, which report
/// 404, 409 and 412 as status codes (no exceptions) and let PermissionKit own the JSON.
/// </summary>
public sealed class PermissionKitCosmosContext
{
    internal const string ResourcePk = "res";
    internal const string DefaultPk = "default";
    internal const string GrantId = "grant";

    public PermissionKitCosmosContext(Database database, IOptions<PermissionKitCosmosOptions> options)
        : this(database.GetContainer(options.Value.ContainerName), options.Value) { }

    public PermissionKitCosmosContext(Container container, PermissionKitCosmosOptions options)
    {
        Container = container;
        Options = options;
    }

    public Container Container { get; }
    public PermissionKitCosmosOptions Options { get; }

    internal static string RolePk(string roleKey) => "r|" + roleKey;
    internal static string UserPk(string userKey) => "u|" + userKey;

    /// <summary>Resource ids are the lower-cased name; ids may not contain / \ ? #, so escape them.</summary>
    internal static string ResourceId(string name) => Uri.EscapeDataString(name.ToLowerInvariant());

    private static MemoryStream Body<T>(T doc) => new(JsonSerializer.SerializeToUtf8Bytes(doc));

    private static async Task<T> ReadBodyAsync<T>(ResponseMessage r, CancellationToken ct)
    {
        using (r)
        {
            return (await JsonSerializer.DeserializeAsync<T>(r.Content, cancellationToken: ct).ConfigureAwait(false))!;
        }
    }

    internal async Task<T?> ReadAsync<T>(string id, string pk, CancellationToken ct) where T : class
    {
        var r = await Container.ReadItemStreamAsync(id, new PartitionKey(pk), cancellationToken: ct).ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.NotFound) { r.Dispose(); return null; }
        r.EnsureSuccessStatusCode();
        return await ReadBodyAsync<T>(r, ct).ConfigureAwait(false);
    }

    /// <summary>False when the item already exists (409).</summary>
    internal async Task<bool> CreateAsync<T>(T doc, string pk, CancellationToken ct)
    {
        using var r = await Container.CreateItemStreamAsync(Body(doc), new PartitionKey(pk), cancellationToken: ct).ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.Conflict) return false;
        r.EnsureSuccessStatusCode();
        return true;
    }

    /// <summary>False when the ETag no longer matches (412) or the item vanished (404): re-read and retry.</summary>
    internal async Task<bool> ReplaceAsync<T>(T doc, string id, string pk, string? etag, CancellationToken ct)
    {
        using var r = await Container.ReplaceItemStreamAsync(Body(doc), id, new PartitionKey(pk),
            new ItemRequestOptions { IfMatchEtag = etag }, ct).ConfigureAwait(false);
        if (r.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.NotFound) return false;
        r.EnsureSuccessStatusCode();
        return true;
    }

    /// <summary>True when deleted or already gone; false on an ETag mismatch (412).</summary>
    internal async Task<bool> DeleteAsync(string id, string pk, string? etag, CancellationToken ct)
    {
        using var r = await Container.DeleteItemStreamAsync(id, new PartitionKey(pk),
            new ItemRequestOptions { IfMatchEtag = etag }, ct).ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.PreconditionFailed) return false;
        if (r.StatusCode == HttpStatusCode.NotFound) return true;
        r.EnsureSuccessStatusCode();
        return true;
    }

    /// <summary>Runs a query; pass a partition key to stay in one logical partition (cheap), or null to fan out.</summary>
    internal async Task<List<T>> QueryAsync<T>(QueryDefinition query, string? pk, CancellationToken ct)
    {
        var options = new QueryRequestOptions();
        if (pk is not null) options.PartitionKey = new PartitionKey(pk);
        var result = new List<T>();
        using var iterator = Container.GetItemQueryStreamIterator(query, requestOptions: options);
        while (iterator.HasMoreResults)
        {
            using var page = await iterator.ReadNextAsync(ct).ConfigureAwait(false);
            page.EnsureSuccessStatusCode();
            using var json = await JsonDocument.ParseAsync(page.Content, cancellationToken: ct).ConfigureAwait(false);
            foreach (var element in json.RootElement.GetProperty("Documents").EnumerateArray())
                result.Add(element.Deserialize<T>()!);
        }
        return result;
    }

    /// <summary>Resources declaring any of the lower-cased permission keys. One partition, so cheap.</summary>
    internal async Task<List<ResourceDoc>> FindResourcesByKeysAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var result = new Dictionary<string, ResourceDoc>();
        foreach (var chunk in keys.Chunk(500))
        {
            var q = new QueryDefinition(
                "SELECT * FROM c WHERE EXISTS(SELECT VALUE 1 FROM k IN c.keys WHERE ARRAY_CONTAINS(@keys, k))")
                .WithParameter("@keys", chunk);
            foreach (var doc in await QueryAsync<ResourceDoc>(q, ResourcePk, ct).ConfigureAwait(false)) result[doc.Id] = doc;
        }
        return result.Values.ToList();
    }

    /// <summary>
    /// Removes the permissions (lower-cased keys) from every role, user and the default set; emptied documents are deleted.
    /// Grants live in their own partitions, so this is a cross-partition query plus one write per affected grant. It only runs
    /// when a resource is deleted or loses a permission. Idempotent and safe to repeat after a crash.
    /// </summary>
    internal async Task RemoveGrantsAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        if (keys.Count == 0) return;
        foreach (var chunk in keys.Chunk(500))
        {
            var removed = new HashSet<string>(chunk);
            var q = new QueryDefinition(
                "SELECT * FROM c WHERE c.type != 'resource' AND EXISTS(SELECT VALUE 1 FROM k IN c.keys WHERE ARRAY_CONTAINS(@keys, k))")
                .WithParameter("@keys", chunk);
            foreach (var found in await QueryAsync<GrantDoc>(q, null, ct).ConfigureAwait(false))
            {
                var doc = found;
                for (var attempt = 0; ; attempt++)
                {
                    if (attempt == 8) throw new InvalidOperationException("A grant kept changing while its permissions were being removed; try again.");
                    var remaining = doc.Keys.Where(k => !removed.Contains(k)).ToList();
                    bool done;
                    if (remaining.Count == 0) done = await DeleteAsync(doc.Id, doc.Pk, doc.ETag, ct).ConfigureAwait(false);
                    else
                    {
                        doc.Keys = remaining;
                        done = await ReplaceAsync(doc, doc.Id, doc.Pk, doc.ETag, ct).ConfigureAwait(false);
                    }
                    if (done) break;
                    var fresh = await ReadAsync<GrantDoc>(doc.Id, doc.Pk, ct).ConfigureAwait(false);
                    if (fresh is null) break;
                    doc = fresh;
                }
            }
        }
    }
}
