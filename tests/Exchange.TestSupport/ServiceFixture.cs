using Exchange.Infrastructure.Persistence;
using Exchange.Application.Flows;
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
        new(ConnectionString, BrokerConnectionString) { Exchange = new ExchangeSwitch(true) };

    /// <summary>Widens <c>exchange-svc</c>'s write to Ordering's and Shipping's events, past ADR-036.</summary>
    protected override string? HarnessWrite(string granted) =>
        "^(exchange-|Common\\.Contracts|Exchange\\.Infrastructure\\.Messaging:|MassTransit:)";
}
