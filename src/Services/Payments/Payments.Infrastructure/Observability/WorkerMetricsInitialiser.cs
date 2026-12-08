using Common.Application;
using Common.Infrastructure.Messaging;
using Microsoft.Extensions.Hosting;
using Payments.Application.Intents.CapturePayment;
using Payments.Infrastructure.Provider;
using Payments.Infrastructure.Reconciliation;

namespace Payments.Infrastructure.Observability;

/// <summary>The worker host's <see cref="MetricsInitialiser"/>, over the types that host registers (§13.6).</summary>
/// <remarks>Its own, as the API's takes <c>OutboxMetrics</c>, which this host does not register (ADR-250).</remarks>
public sealed class WorkerMetricsInitialiser : IHostedService
{
    /// <summary>Resolving the parameters is the whole job; the guards make it a read (§13.6).</summary>
    public WorkerMetricsInitialiser(
        MessagingMetrics messaging,
        RequestMetrics requests,
        ProviderMetrics provider,
        CaptureMetrics captures,
        ReconciliationMetrics reconciliation)
    {
        ArgumentNullException.ThrowIfNull(messaging);
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(captures);
        ArgumentNullException.ThrowIfNull(reconciliation);
    }

    // `cancellationToken`, not `ct`: CA1725 keeps the interface's name, an error under ADR-019.
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
