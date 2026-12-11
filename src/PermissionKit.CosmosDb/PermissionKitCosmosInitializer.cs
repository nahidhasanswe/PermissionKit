using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Hosting;

namespace PermissionKit.CosmosDb;

/// <summary>Cosmos DB has no migrations: this creates the container the stores use. Safe to run repeatedly.</summary>
public static class PermissionKitCosmosInitializer
{
    /// <summary>Creates the database (if missing) and the container with partition key <c>/pk</c>.</summary>
    public static async Task EnsureContainersAsync(
        Database database, PermissionKitCosmosOptions? options = null, CancellationToken ct = default)
    {
        options ??= new PermissionKitCosmosOptions();
        var client = database.Client;
        await client.CreateDatabaseIfNotExistsAsync(database.Id, cancellationToken: ct).ConfigureAwait(false);
        await database.CreateContainerIfNotExistsAsync(
            new ContainerProperties(options.ContainerName, "/pk"), options.ContainerThroughput, cancellationToken: ct).ConfigureAwait(false);
    }
}

internal sealed class CosmosContainerInitializer : IHostedService
{
    private readonly Database _database;
    private readonly PermissionKitCosmosContext _context;

    public CosmosContainerInitializer(Database database, PermissionKitCosmosContext context)
    {
        _database = database;
        _context = context;
    }

    public Task StartAsync(CancellationToken ct) =>
        PermissionKitCosmosInitializer.EnsureContainersAsync(_database, _context.Options, ct);

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
