using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Driver;

namespace PermissionKit.MongoDb;

/// <summary>Holds the transaction session of the unit of work that is currently running in this scope, if any.</summary>
public sealed class MongoSessionAccessor
{
    internal IClientSessionHandle? Session { get; set; }
}

/// <summary>Finds out once whether the server can run transactions (replica set or sharded cluster).</summary>
public sealed class MongoTransactionSupport
{
    private readonly Lazy<Task<bool>> _supported;

    public MongoTransactionSupport(IMongoClient client)
    {
        Client = client;
        _supported = new Lazy<Task<bool>>(DetectAsync);
    }

    internal IMongoClient Client { get; }

    public Task<bool> IsSupportedAsync() => _supported.Value;

    private async Task<bool> DetectAsync()
    {
        var hello = await Client.GetDatabase("admin")
            .RunCommandAsync<BsonDocument>(new BsonDocument("hello", 1)).ConfigureAwait(false);
        return hello.Contains("setName") || hello.GetValue("msg", "") == "isdbgrid";
    }
}

/// <summary>Collection calls that join the running transaction when there is one.</summary>
internal static class Ops
{
    public static async Task<List<TDoc>> ListAsync<TDoc>(
        this IMongoCollection<TDoc> c, IClientSessionHandle? s, FilterDefinition<TDoc> filter, CancellationToken ct,
        SortDefinition<TDoc>? sort = null, int? skip = null, int? limit = null)
    {
        var find = s is null ? c.Find(filter) : c.Find(s, filter);
        if (sort is not null) find = find.Sort(sort);
        if (skip is not null) find = find.Skip(skip);
        if (limit is not null) find = find.Limit(limit);
        return await find.ToListAsync(ct).ConfigureAwait(false);
    }

    public static async Task<TDoc?> OneAsync<TDoc>(
        this IMongoCollection<TDoc> c, IClientSessionHandle? s, FilterDefinition<TDoc> filter, CancellationToken ct) where TDoc : class
    {
        var list = await c.ListAsync(s, filter, ct, limit: 1).ConfigureAwait(false);
        return list.Count == 0 ? null : list[0];
    }

    public static Task InsertAsync<TDoc>(this IMongoCollection<TDoc> c, IClientSessionHandle? s, TDoc doc, CancellationToken ct) =>
        s is null ? c.InsertOneAsync(doc, cancellationToken: ct) : c.InsertOneAsync(s, doc, cancellationToken: ct);

    public static async Task<long> ReplaceAsync<TDoc>(
        this IMongoCollection<TDoc> c, IClientSessionHandle? s, FilterDefinition<TDoc> filter, TDoc doc, CancellationToken ct)
    {
        var r = s is null ? await c.ReplaceOneAsync(filter, doc, cancellationToken: ct).ConfigureAwait(false)
                          : await c.ReplaceOneAsync(s, filter, doc, cancellationToken: ct).ConfigureAwait(false);
        return r.MatchedCount;
    }

    public static async Task<long> DeleteAsync<TDoc>(
        this IMongoCollection<TDoc> c, IClientSessionHandle? s, FilterDefinition<TDoc> filter, CancellationToken ct)
    {
        var r = s is null ? await c.DeleteManyAsync(filter, ct).ConfigureAwait(false)
                          : await c.DeleteManyAsync(s, filter, cancellationToken: ct).ConfigureAwait(false);
        return r.DeletedCount;
    }

    public static Task UpdateManyAsync<TDoc>(
        this IMongoCollection<TDoc> c, IClientSessionHandle? s, FilterDefinition<TDoc> filter, UpdateDefinition<TDoc> update, CancellationToken ct) =>
        s is null ? c.UpdateManyAsync(filter, update, cancellationToken: ct) : c.UpdateManyAsync(s, filter, update, cancellationToken: ct);

    public static bool IsDuplicateKey(Exception e) =>
        e is MongoWriteException { WriteError.Category: ServerErrorCategory.DuplicateKey }
        || e is MongoBulkWriteException { WriteErrors.Count: > 0 } b && b.WriteErrors.Any(w => w.Category == ServerErrorCategory.DuplicateKey);
}
