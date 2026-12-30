using System.Reflection;
using DotNet.Testcontainers.Containers;
using Receipts.Infrastructure.Persistence;
using Receipts.Migrator;
using Common.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Receipts.Infrastructure.Fiscal;
using Receipts.Infrastructure.Retention;
using Testcontainers.RabbitMq;
using WireMock.Server;
using WireMock.Settings;
using Xunit;

namespace Receipts.TestSupport;

/// <summary>Receipts's names, migrator and factory over the shared body (ADR-056).</summary>
public sealed class ServiceFixture()
    : ServiceFixture<ReceiptsApiFactory, Program, ReceiptsDbContext>("Receipts")
{
    /// <summary>The broker as the host dials it.</summary>
    public string Broker => BrokerConnectionString;

    /// <summary>Takes the broker down for <paramref name="down"/> and back, on the port it had.</summary>
    public async Task RestartBrokerAsync(TimeSpan down)
    {
        // By reflection, since the base keeps its container to itself and no other suite restarts one.
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        Type shared = GetType().BaseType!;
        RabbitMqContainer broker = (RabbitMqContainer)shared.GetField("_rabbit", Hidden)!.GetValue(this)!;
        CancellationToken ct = TestContext.Current.CancellationToken;

        await RunAsync("stop_app");
        await Task.Delay(down, ct);
        await RunAsync("start_app");

        // The boot imports definitions.json again, which takes back what the harness was granted beyond it.
        await (Task)shared.GetMethod("WidenWriteForTheHarnessAsync", Hidden)!.Invoke(this, null)!;

        async Task RunAsync(string command)
        {
            ExecResult result = await broker.ExecAsync(["rabbitmqctl", command], ct);
            if (result.ExitCode != 0)
                throw new InvalidOperationException($"rabbitmqctl {command}: {result.Stdout} {result.Stderr}");
        }
    }

    /// <summary>The fiscal channel, in process over the mappings Compose mounts (§14.1).</summary>
    public WireMockServer Channel { get; private set; } = null!;

    /// <summary>Runs exactly one issuing pass, with no timers and no waiting.</summary>
    public Task<int> RunIssuingPassAsync() =>
        Factory.Services
            .GetRequiredService<ReceiptIssuer>()
            .RunOnceAsync(TestContext.Current.CancellationToken);

    /// <summary>Runs exactly one pass of the receipts' own retention, with no timers and no waiting.</summary>
    public Task<(int Orders, int Receipts)> PurgeReceiptsAsync() =>
        Factory.Services
            .GetRequiredService<ReceiptsRetentionService>()
            .PurgeAsync(TestContext.Current.CancellationToken);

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
        new(ConnectionString, BrokerConnectionString, Channel.Urls[0] + "/");

    // Loopback, not every interface, which a workstation firewall stops to ask about.
    protected override Task StartStubsAsync()
    {
        Channel = WireMockServer.Start(new WireMockServerSettings { Urls = ["http://127.0.0.1:0"] });
        ResetStubs();
        return Task.CompletedTask;
    }

    // An answer a test adds outlives a log reset, and would reach the next test.
    protected override void ResetStubs()
    {
        Channel.ResetMappings();
        Channel.ReadStaticMappings(SimulatorMappings.Directory());
        Channel.ResetLogEntries();
    }

    protected override ValueTask DisposeStubsAsync()
    {
        Channel?.Stop();
        return ValueTask.CompletedTask;
    }

    /// <summary>Widens <c>receipts-svc</c>'s write to Ordering's and Payments' events, past ADR-036.</summary>
    protected override string? HarnessWrite(string granted) =>
        "^(receipts-|privacy-completions$|Common\\.Contracts|Receipts\\.Infrastructure\\.Messaging:|MassTransit:)";
}
