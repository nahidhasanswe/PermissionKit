using System;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Driver;
using PermissionKit.Abstractions;

namespace PermissionKit.MongoDb;

/// <summary>
/// Runs the work in a MongoDB transaction when the server supports them (replica set or sharded cluster), and joins one
/// that is already running. On a standalone server there are no transactions: each write is still atomic per document,
/// and the cascades are ordered and idempotent (see <see cref="MongoResourceStore"/>), so re-running finishes them.
/// </summary>
public sealed class MongoPermissionKitUnitOfWork : IPermissionKitUnitOfWork
{
    private readonly MongoSessionAccessor _session;
    private readonly MongoTransactionSupport _support;

    public MongoPermissionKitUnitOfWork(MongoSessionAccessor session, MongoTransactionSupport support)
    {
        _session = session;
        _support = support;
    }

    public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
    {
        if (_session.Session is not null || !await _support.IsSupportedAsync().ConfigureAwait(false))
        {
            await work(ct).ConfigureAwait(false);
            return;
        }

        using var session = await _support.Client.StartSessionAsync(cancellationToken: ct).ConfigureAwait(false);
        _session.Session = session;
        try
        {
            await session.WithTransactionAsync(async (_, token) =>
            {
                await work(token).ConfigureAwait(false);
                return true;
            }, cancellationToken: ct).ConfigureAwait(false);
        }
        finally
        {
            _session.Session = null;
        }
    }
}
