using Common.Application;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Exchange.Infrastructure.Export;
using Exchange.Infrastructure.Import;
using Microsoft.Extensions.Hosting;

namespace Exchange.Infrastructure.Observability;

/// <summary>Constructs each metrics type at startup: an instrument never constructed does not exist (§13.6).</summary>
public sealed class MetricsInitialiser : IHostedService
{
    /// <summary>Resolving the parameters is the whole job; the guards are the read CS9113 asks for.</summary>
    public MetricsInitialiser(
        OutboxMetrics outbox,
        MessagingMetrics messaging,
        RequestMetrics requests,
        ImportMetrics imports,
        ExportMetrics exports,
        ExchangeMetrics exchange)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(messaging);
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(imports);
        ArgumentNullException.ThrowIfNull(exports);
        ArgumentNullException.ThrowIfNull(exchange);
    }

    // `cancellationToken`, not `ct`: CA1725 matches the interface's parameter name, and ADR-019 makes it an error.
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
