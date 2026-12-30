using Common.Infrastructure.Transport;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using Wolverine.RabbitMQ.Internal;
using Wolverine.Runtime;
using Wolverine.Transports;

namespace Receipts.Infrastructure.Messaging;

/// <summary>Starts Wolverine once the broker answers, so an outage fails readiness and not boot (§13.5).</summary>
/// <remarks>
/// Wolverine either refuses to start with no broker or starts without the transport and never tries it again, and one
/// runtime starts once, so the wait §13.5 asks for is made before it.
/// </remarks>
internal sealed class BusStarter(
    IWolverineRuntime runtime,
    Uri broker,
    IHostApplicationLifetime lifetime,
    ILogger<BusStarter> log) : BackgroundService, IHealthCheck
{
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(1);

    private static readonly Action<ILogger, string, Exception?> Unreachable =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(1, nameof(Unreachable)),
            "The broker at {Host} did not answer; the bus is not started yet.");

    private static readonly Action<ILogger, string, Exception?> Running =
        LoggerMessage.Define<string>(LogLevel.Information, new EventId(3, nameof(Running)), "Bus started: {Host}");

    private static readonly Action<ILogger, Exception?> Failed =
        LoggerMessage.Define(LogLevel.Critical, new EventId(2, nameof(Failed)), "The bus failed to start.");

    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WolverineTransportHealthCheck? _transport;

    /// <summary>Ends when the runtime has declared its topology and listens, or with what stopped it.</summary>
    public Task Started => _started.Task;

    /// <summary>The address as a client of its own reads it, with TLS and the chain verified (ADR-079).</summary>
    public static void Dial(ConnectionFactory factory, Uri broker)
    {
        factory.Uri = broker;
        factory.Ssl.Enabled = TransportSecurity.IsTls(broker);
        factory.Ssl.ServerName = broker.Host;
    }

    public async Task<bool> IsConnectedAsync(CancellationToken ct) =>
        _started.Task.IsCompletedSuccessfully &&
        (await _transport!.CheckHealthAsync(ct)).Status != TransportHealthStatus.Unhealthy;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken) =>
        await IsConnectedAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(context.Registration.FailureStatus, "The bus is not connected.");

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await ((IHostedService)runtime).StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ConnectionFactory probe = new();
        Dial(probe, broker);

        while (true)
        {
            try
            {
                await using IConnection reached = await probe.CreateConnectionAsync(stoppingToken);
                break;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                Unreachable(log, broker.Host, ex);
                await Task.Delay(Retry, stoppingToken);
            }
        }

        try
        {
            await ((IHostedService)runtime).StartAsync(stoppingToken);
            _transport = runtime.Options.Transports.GetOrCreate<RabbitMqTransport>().BuildHealthCheck(runtime);
            _started.SetResult();
            Running(log, broker.Host, null);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            // A runtime that failed part-way cannot be started again; the process can.
            Failed(log, ex);
            _started.SetException(ex);
            lifetime.StopApplication();
        }
    }
}
