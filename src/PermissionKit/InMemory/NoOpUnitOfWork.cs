using System;
using System.Threading;
using System.Threading.Tasks;
using PermissionKit.Abstractions;

namespace PermissionKit;

/// <summary>Runs the work directly, with no atomicity. The default when the store has no transactions.</summary>
public sealed class NoOpUnitOfWork : IPermissionKitUnitOfWork
{
    public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
}
