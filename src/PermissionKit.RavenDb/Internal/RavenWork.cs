using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using PermissionKit.RavenDb.Documents;
using Raven.Client.Documents;
using Raven.Client.Documents.Commands.Batches;
using Raven.Client.Documents.Operations;
using Raven.Client.Documents.Session;
using Raven.Client.Exceptions;

namespace PermissionKit.RavenDb;

/// <summary>The singleton wrapper around the host's document store. Not disposable on purpose: the container must not dispose it.</summary>
internal sealed class RavenStoreHolder
{
    private readonly Func<IServiceProvider, IDocumentStore> _factory;
    private readonly IServiceProvider _services;
    private IDocumentStore? _store;

    public RavenStoreHolder(Func<IServiceProvider, IDocumentStore> factory, IServiceProvider services)
    {
        _factory = factory;
        _services = services;
    }

    public IDocumentStore Store => _store ??= _factory(_services);
}

/// <summary>One open session plus the grant documents touched through it (queries cannot see pending changes, these can be loaded).</summary>
internal sealed class RavenWork
{
    public RavenWork(IAsyncDocumentSession session) => Session = session;
    public IAsyncDocumentSession Session { get; }
    public HashSet<string> TouchedGrantIds { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Resource documents that were only read to validate a grant.</summary>
    public HashSet<string> GuardedIds { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Queues a no-op patch carrying the change vector of every merely-read resource, so the save fails (and the work repeats) when
    /// one was changed or deleted by another writer meanwhile. A no-op patch writes nothing, so grants on the same resource do not
    /// conflict with each other. Resources this session writes or deletes itself are checked by the write and skipped here.
    /// </summary>
    public async Task FlushGuardsAsync(CancellationToken ct)
    {
        foreach (var id in GuardedIds)
        {
            var doc = await Session.LoadAsync<PkResource>(id, ct).ConfigureAwait(false);
            if (doc is null || Session.Advanced.HasChanged(doc)) continue;
            var changeVector = Session.Advanced.GetChangeVectorFor(doc);
            if (changeVector is null) continue; // created in this session
            Session.Advanced.Defer(new PatchCommandData(id, changeVector, new PatchRequest { Script = "return;" }));
        }
        GuardedIds.Clear();
    }
}

/// <summary>
/// Scoped per request. While a unit of work runs, <see cref="Current"/> is its single session: every store write joins it and
/// nothing is saved until the unit of work ends. Outside a unit of work every write opens its own session, saves once (one
/// transaction over all documents it touched, cascades included) and retries on a concurrency conflict.
/// </summary>
public sealed class RavenSessionAccessor
{
    private const int MaxRequestsPerSession = 100_000;
    private readonly RavenStoreHolder _holder;
    private readonly PermissionKitRavenOptions _options;

    internal RavenSessionAccessor(RavenStoreHolder holder, PermissionKitRavenOptions options)
    {
        _holder = holder;
        _options = options;
    }

    /// <summary>For hosts that wire the stores by hand: one accessor per scope (request), shared by the stores of that scope.</summary>
    public RavenSessionAccessor(IDocumentStore store, PermissionKitRavenOptions? options = null)
        : this(new RavenStoreHolder(_ => store, null!), options ?? new PermissionKitRavenOptions())
    {
    }

    internal RavenWork? Current { get; set; }
    internal PermissionKitRavenOptions Options => _options;

    internal RavenWork Open()
    {
        var session = _holder.Store.OpenAsyncSession();
        // Every document the session writes (or deletes) must be unchanged since it was loaded. Documents that are only read to validate a
        // write get the explicit check in Grants.EnsureDeclaredAsync.
        session.Advanced.OptimisticConcurrencyMode = OptimisticConcurrencyMode.Writes;
        session.Advanced.MaxNumberOfRequestsPerSession = MaxRequestsPerSession;
        return new RavenWork(session);
    }

    internal async Task<T> ReadAsync<T>(Func<RavenWork, Task<T>> read)
    {
        if (Current is { } work) return await read(work).ConfigureAwait(false);
        var own = Open();
        using (own.Session) return await read(own).ConfigureAwait(false);
    }

    internal async Task WriteAsync(Func<RavenWork, Task> write, CancellationToken ct)
    {
        if (Current is { } work)
        {
            await write(work).ConfigureAwait(false);
            return;
        }
        await RunWithRetryAsync(async (own, token) => { await write(own).ConfigureAwait(false); }, ct).ConfigureAwait(false);
    }

    /// <summary>Runs <paramref name="body"/> in a fresh session and saves; starts over when another writer got there first.</summary>
    internal async Task RunWithRetryAsync(Func<RavenWork, CancellationToken, Task> body, CancellationToken ct)
    {
        var attempts = Math.Max(1, _options.MaxConcurrencyRetries);
        for (var attempt = 1; ; attempt++)
        {
            var own = Open();
            try
            {
                using (own.Session)
                {
                    await body(own, ct).ConfigureAwait(false);
                    await own.FlushGuardsAsync(ct).ConfigureAwait(false);
                    await own.Session.SaveChangesAsync(ct).ConfigureAwait(false);
                }
                return;
            }
            catch (ConcurrencyException) when (attempt < attempts)
            {
                await Task.Delay(Random.Shared.Next(1, 5 * attempt + 5), ct).ConfigureAwait(false);
            }
            catch (ConcurrencyException)
            {
                throw new InvalidOperationException("The permissions kept changing while they were being updated; try again.");
            }
        }
    }
}
