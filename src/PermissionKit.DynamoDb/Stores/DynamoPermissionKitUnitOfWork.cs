using System;
using System.Threading;
using System.Threading.Tasks;
using Amazon.DynamoDBv2.Model;

namespace PermissionKit.DynamoDb;

/// <summary>
/// DynamoDB has no transaction that spans reads and writes, so the work simply runs. Each store write is atomic per item
/// and retries its own version conflicts, and cascades are ordered and idempotent, so re-running finishes them. If a
/// conditional-write conflict still escapes the work (for example from your own code), the whole work is run again, up to
/// three times; make work that is passed here safe to repeat. A failure part-way through is NOT rolled back.
/// </summary>
public sealed class DynamoPermissionKitUnitOfWork : Abstractions.IPermissionKitUnitOfWork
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
            catch (ConditionalCheckFailedException) when (attempt < Attempts)
            {
                await DynamoTables.BackoffAsync(attempt, ct).ConfigureAwait(false);
            }
        }
    }
}
