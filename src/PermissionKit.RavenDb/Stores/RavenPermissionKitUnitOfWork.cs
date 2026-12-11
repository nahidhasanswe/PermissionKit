using System;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit.RavenDb;

/// <summary>
/// One RavenDB session for the whole unit of work: every store call made inside <c>work</c> joins it (reads see its pending
/// changes), and a single <c>SaveChanges</c> at the end commits all documents in one ACID transaction. When the work throws,
/// nothing is saved (rollback is just discarding the session). If another writer changed a document this session read or
/// wrote, the save fails with a concurrency conflict and the whole work runs again in a fresh session, so <c>work</c> must be
/// safe to repeat. Nested calls join the outer unit of work.
/// </summary>
public sealed class RavenPermissionKitUnitOfWork : IPermissionKitUnitOfWork
{
    private readonly RavenSessionAccessor _accessor;

    public RavenPermissionKitUnitOfWork(RavenSessionAccessor accessor) => _accessor = accessor;

    public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
    {
        if (_accessor.Current is not null)
        {
            await work(ct).ConfigureAwait(false);
            return;
        }
        await _accessor.RunWithRetryAsync(async (own, token) =>
        {
            _accessor.Current = own;
            try { await work(token).ConfigureAwait(false); }
            finally { _accessor.Current = null; }
        }, ct).ConfigureAwait(false);
    }
}
