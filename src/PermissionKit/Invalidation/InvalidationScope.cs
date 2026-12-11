using System;
using System.Threading;

namespace PermissionKit;

/// <summary>
/// The managers invalidate the cache themselves, after their transaction has committed and only for what changed (one user,
/// or everything). While they run, the store wrappers stay quiet so a user change does not flush every user's policy.
/// </summary>
internal static class InvalidationScope
{
    private static readonly AsyncLocal<int> Depth = new();

    public static bool IsSuppressed => Depth.Value > 0;

    public static IDisposable Suppress()
    {
        Depth.Value++;
        return new Restore();
    }

    private sealed class Restore : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            Depth.Value--;
        }
    }
}

internal static class UnitOfWorkExtensions
{
    /// <summary>Runs the work with the store wrappers suppressed; the calling manager invalidates after the commit.</summary>
    public static async System.Threading.Tasks.Task ExecuteQuietlyAsync(
        this PermissionKit.Abstractions.IPermissionKitUnitOfWork uow,
        Func<CancellationToken, System.Threading.Tasks.Task> work, CancellationToken ct)
    {
        using (InvalidationScope.Suppress())
            await uow.ExecuteAsync(work, ct).ConfigureAwait(false);
    }
}
