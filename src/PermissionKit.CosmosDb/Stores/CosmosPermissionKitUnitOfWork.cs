using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Azure.Cosmos;
using PermissionKit.Abstractions;

namespace PermissionKit.CosmosDb;

/// <summary>
/// Cosmos DB has no transactions across partitions and PermissionKit spreads its data over many partitions, so this runs
/// the work directly, not atomically. Every manager write is validate, diff and write against ETag-guarded items and is
/// idempotent, so when a concurrent writer wins (412 Precondition Failed or 409 Conflict) the whole work is simply run
/// again, up to three attempts. A failure half way leaves each item either old or new, and cascades are ordered so a grant
/// of an undeclared permission never survives (see <see cref="CosmosResourceStore"/>).
/// </summary>
public sealed class CosmosPermissionKitUnitOfWork : IPermissionKitUnitOfWork
{
    private const int Attempts = 3;

    public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await work(ct).ConfigureAwait(false);
                return;
            }
            catch (CosmosException e) when (attempt < Attempts
                && e.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict)
            {
            }
        }
    }
}
