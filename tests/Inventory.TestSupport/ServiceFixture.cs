using Inventory.Infrastructure.Persistence;
using Inventory.Migrator;
using Common.TestSupport;
using Inventory.Infrastructure.Persistence.Migrations;
using Microsoft.Data.SqlClient;
using Xunit;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.TestSupport;

/// <summary>Inventory's names, migrator and factory over the shared body (ADR-056).</summary>
public sealed class ServiceFixture()
    : ServiceFixture<InventoryApiFactory, Program, InventoryDbContext>("Inventory", redis: true)
{
    /// <summary>Runs the real §7.4 job host; a null argument leaves that key unset.</summary>
    public static Task<int> RunMigratorAsync(
        string? migratorConnectionString,
        string? runtimeConnectionString = null) =>
        MigratorRun.RunAsync(
            "Inventory",
            MigratorHost.Build,
            (services, ct) => MigratorCommand.RunAsync(services, ct),
            migratorConnectionString,
            runtimeConnectionString);

    protected override Task<int> MigrateAsync(string connectionString) => RunMigratorAsync(connectionString);

    // Real servers rather than the factory's unreachable default, because §8.5's store claims keys on one.
    protected override InventoryApiFactory CreateFactory() =>
        new(ConnectionString, BrokerConnectionString, RedisCacheConnectionString, RedisCoordinationConnectionString);

    // ADR-317's first location, which every deployment has and the stock rows a test seeds are kept at.
    protected override async Task RestoreMigratedRowsAsync(SqlConnection connection)
    {
        await using SqlCommand insert = new(
            "INSERT INTO inventory.Locations (Id, Code, Name, Rank, Enabled) VALUES (@Id, N'MAIN', N'Main', 0, 1);",
            connection);
        insert.Parameters.AddWithValue("@Id", AddLocations.FirstLocationId);
        await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Widens <c>inventory-svc</c>'s write to Ordering's and Shipping's events, past ADR-036.</summary>
    protected override string? HarnessWrite(string granted) =>
        "^(inventory-|Common\\.Contracts|Inventory\\.Infrastructure\\.Messaging:|MassTransit:)";
}
