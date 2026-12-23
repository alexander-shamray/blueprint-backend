using Exchange.Infrastructure.Persistence;
using Exchange.Migrator;
using Common.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Exchange.TestSupport;

/// <summary>Exchange's names, migrator and factory over the shared body (ADR-056).</summary>
public sealed class ServiceFixture()
    : ServiceFixture<ExchangeApiFactory, Program, ExchangeDbContext>("Exchange")
{
    /// <summary>Runs the real §7.4 job host; a null argument leaves that key unset.</summary>
    public static Task<int> RunMigratorAsync(
        string? migratorConnectionString,
        string? runtimeConnectionString = null) =>
        MigratorRun.RunAsync(
            "Exchange",
            MigratorHost.Build,
            (services, ct) => MigratorCommand.RunAsync(services, ct),
            migratorConnectionString,
            runtimeConnectionString);

    protected override Task<int> MigrateAsync(string connectionString) => RunMigratorAsync(connectionString);

    protected override ExchangeApiFactory CreateFactory() =>
        new(ConnectionString, BrokerConnectionString);
}
