using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PermissionKit.Abstractions;

namespace PermissionKit.EntityFrameworkCore;

/// <summary>
/// Runs the work in one database transaction, joining the caller's transaction if one is already open. If the database
/// rejects the commit because another writer got there first (a unique-index or concurrency conflict), the whole unit is
/// run again, up to <see cref="PermissionKitEfWriteOptions.MaxAttempts"/> times in total, with a short random pause between
/// tries so two colliding writers do not collide again: the work re-reads and re-diffs, so the next try sees the other
/// writer's rows. When every attempt fails, the last exception is thrown. Not retried when the caller already opened a
/// transaction: that transaction is theirs to retry.
/// </summary>
public sealed class EfPermissionKitUnitOfWork<TContext> : IPermissionKitUnitOfWork where TContext : DbContext
{
    private readonly TContext _db;
    private readonly int _maxAttempts;

    public EfPermissionKitUnitOfWork(TContext db) : this(db, null)
    {
    }

    public EfPermissionKitUnitOfWork(TContext db, IOptions<PermissionKitEfWriteOptions>? options)
    {
        _db = db;
        _maxAttempts = Math.Max(1, options?.Value.MaxAttempts ?? new PermissionKitEfWriteOptions().MaxAttempts);
    }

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
            catch (DbUpdateException) when (attempt < _maxAttempts && !ct.IsCancellationRequested)
            {
                // Lost a race with a concurrent writer; the transaction has been rolled back, so go again after a
                // short, growing, random pause.
                await Task.Delay(Random.Shared.Next(5, 20 * attempt + 5), ct).ConfigureAwait(false);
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
