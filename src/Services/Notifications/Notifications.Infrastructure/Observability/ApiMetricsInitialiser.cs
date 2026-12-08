using Common.Application;
using Microsoft.Extensions.Hosting;

namespace Notifications.Infrastructure.Observability;

/// <summary>The API host's <see cref="MetricsInitialiser"/>, over the one type that host registers (§13.6).</summary>
public sealed class ApiMetricsInitialiser : IHostedService
{
    /// <summary>Resolving the parameter is the whole job; the guard is the read CS9113 asks for.</summary>
    public ApiMetricsInitialiser(RequestMetrics requests) => ArgumentNullException.ThrowIfNull(requests);

    // `cancellationToken`, not `ct`: CA1725 matches the interface's parameter name, and ADR-019 makes it an error.
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
