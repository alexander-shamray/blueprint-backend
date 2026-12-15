using Receipts.Infrastructure.Persistence;
using Receipts.Migrator;
using Common.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Receipts.TestSupport;

/// <summary>Receipts's names, migrator and factory over the shared body (ADR-056).</summary>
public sealed class ServiceFixture()
    : ServiceFixture<ReceiptsApiFactory, Program, ReceiptsDbContext>("Receipts")
{
    /// <summary>Runs the real §7.4 job host; a null argument leaves that key unset.</summary>
    public static Task<int> RunMigratorAsync(
        string? migratorConnectionString,
        string? runtimeConnectionString = null) =>
        MigratorRun.RunAsync(
            "Receipts",
            MigratorHost.Build,
            (services, ct) => MigratorCommand.RunAsync(services, ct),
            migratorConnectionString,
            runtimeConnectionString);

    protected override Task<int> MigrateAsync(string connectionString) => RunMigratorAsync(connectionString);

    protected override ReceiptsApiFactory CreateFactory() =>
        new(ConnectionString, BrokerConnectionString);

    /// <summary>Widens <c>receipts-svc</c>'s write to Ordering's and Payments' events, past ADR-036.</summary>
    protected override string? HarnessWrite(string granted) =>
        "^(receipts-|Common\\.Contracts|Receipts\\.Infrastructure\\.Messaging:|MassTransit:)";
}
