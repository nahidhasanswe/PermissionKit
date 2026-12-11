using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Microsoft.Extensions.Hosting;

namespace PermissionKit.DynamoDb;

/// <summary>
/// DynamoDB has no migrations: this creates the four on-demand (pay-per-request) tables, each with a string hash key
/// <c>Id</c>, and waits until they are active. It is safe to run repeatedly. Run it from a deployment step, or set
/// <see cref="PermissionKitDynamoDbOptions.EnsureTablesOnStartup"/>.
/// </summary>
public static class PermissionKitDynamoDbInitializer
{
    public static async Task EnsureTablesAsync(DynamoTables db, CancellationToken ct = default)
    {
        foreach (var table in db.All) await EnsureTableAsync(db.Client, table, ct).ConfigureAwait(false);
        foreach (var table in db.All) await WaitUntilActiveAsync(db.Client, table, ct).ConfigureAwait(false);
    }

    /// <summary>Deletes the four tables (used by tests and tear-down scripts). Missing tables are ignored.</summary>
    public static async Task DeleteTablesAsync(DynamoTables db, CancellationToken ct = default)
    {
        foreach (var table in db.All)
        {
            try { await db.Client.DeleteTableAsync(table, ct).ConfigureAwait(false); }
            catch (ResourceNotFoundException) { }
            catch (ResourceInUseException) { }
        }
    }

    private static async Task EnsureTableAsync(IAmazonDynamoDB client, string table, CancellationToken ct)
    {
        try
        {
            await client.CreateTableAsync(new CreateTableRequest
            {
                TableName = table,
                BillingMode = BillingMode.PAY_PER_REQUEST,
                AttributeDefinitions = new List<AttributeDefinition> { new(DynamoTables.IdAttribute, ScalarAttributeType.S) },
                KeySchema = new List<KeySchemaElement> { new(DynamoTables.IdAttribute, KeyType.HASH) },
            }, ct).ConfigureAwait(false);
        }
        catch (ResourceInUseException) { } // already there (or being created)
    }

    private static async Task WaitUntilActiveAsync(IAmazonDynamoDB client, string table, CancellationToken ct)
    {
        for (var i = 0; i < 120; i++)
        {
            var description = await client.DescribeTableAsync(table, ct).ConfigureAwait(false);
            if (description.Table.TableStatus == TableStatus.ACTIVE) return;
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
        throw new TimeoutException($"DynamoDB table '{table}' did not become active in time.");
    }
}

internal sealed class DynamoTableInitializer : IHostedService
{
    private readonly DynamoTables _db;

    public DynamoTableInitializer(DynamoTables db) => _db = db;

    public Task StartAsync(CancellationToken ct) => PermissionKitDynamoDbInitializer.EnsureTablesAsync(_db, ct);

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
