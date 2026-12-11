using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using PermissionKit.RavenDb.Documents;
using Raven.Client.Documents;

namespace PermissionKit.RavenDb;

/// <summary>
/// Deploys the static index the cascade needs (<c>PkGrants/ByKeys</c>). Safe to run repeatedly. Run it from a deployment step,
/// or set <see cref="PermissionKitRavenOptions.EnsureIndexesOnStartup"/>. Without it the first cascade query would create an
/// auto-index instead, which also works but is slower the first time.
/// </summary>
public static class PermissionKitRavenInitializer
{
    public static Task EnsureIndexesAsync(IDocumentStore store, CancellationToken ct = default) =>
        new PkGrants_ByKeys().ExecuteAsync(store, token: ct);
}

internal sealed class RavenIndexInitializer : IHostedService
{
    private readonly RavenStoreHolder _holder;

    public RavenIndexInitializer(RavenStoreHolder holder) => _holder = holder;

    public Task StartAsync(CancellationToken ct) => PermissionKitRavenInitializer.EnsureIndexesAsync(_holder.Store, ct);

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
