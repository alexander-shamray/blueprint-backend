using Common.Infrastructure.Messaging;

namespace Web.Bff.Observability;

/// <summary>Constructs the bus's metrics type at startup: one never constructed has no instrument (§13.6).</summary>
public sealed class MetricsInitialiser : IHostedService
{
    /// <summary>Resolving the parameter is the whole job; the guard is the read CS9113 asks for.</summary>
    public MetricsInitialiser(MessagingMetrics messaging) => ArgumentNullException.ThrowIfNull(messaging);

    // `cancellationToken`, not `ct`: CA1725 matches the interface's parameter name, and ADR-019 makes it an error.
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
