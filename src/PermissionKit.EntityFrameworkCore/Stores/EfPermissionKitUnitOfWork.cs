using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using PermissionKit.Abstractions;

namespace PermissionKit.EntityFrameworkCore;

/// <summary>
/// Runs the work in one database transaction, joining the caller's transaction if one is already open. If the database
/// rejects the commit because another writer got there first (a unique-index or concurrency conflict), the whole unit is
/// run again, up to <see cref="MaxAttempts"/> times in total: the work re-reads and re-diffs, so the second try sees the
/// other writer's rows.
/// </summary>
public sealed class EfPermissionKitUnitOfWork<TContext> : IPermissionKitUnitOfWork where TContext : DbContext
{
    public const int MaxAttempts = 3;

    private readonly TContext _db;

    public EfPermissionKitUnitOfWork(TContext db) => _db = db;

    public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
    {
        if (_db.Database.CurrentTransaction is not null)
        {
            // Not ours to retry: the caller owns the transaction, and a failed statement may have aborted it.
            await work(ct).ConfigureAwait(false);
            return;
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await RunOnceAsync(work, ct).ConfigureAwait(false);
                return;
            }
            catch (DbUpdateException) when (attempt < MaxAttempts && !ct.IsCancellationRequested)
            {
                // Lost a race with a concurrent writer; the transaction has been rolled back, so go again.
            }
        }
    }

    private async Task RunOnceAsync(Func<CancellationToken, Task> work, CancellationToken ct)
    {
        // The strategy wraps the transaction so retrying providers (e.g. SQL Server) can replay it as a unit.
        var strategy = _db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            // A retry starts here again: drop what the failed attempt left half-written in the change tracker.
            PkTracking.DetachPending(_db);
            try
            {
                await using var transaction = await _db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                await work(ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                // Rolled back: tracked entities may now disagree with the database (e.g. a bumped concurrency stamp).
                PkTracking.DetachAll(_db);
                throw;
            }
        }).ConfigureAwait(false);
    }
}
