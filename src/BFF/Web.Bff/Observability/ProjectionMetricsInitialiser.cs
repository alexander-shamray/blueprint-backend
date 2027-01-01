// Removed with: Ordering
namespace Web.Bff.Observability;

/// <summary><see cref="MetricsInitialiser"/>'s job for the projection's gauge, which goes with the orders.</summary>
public sealed class ProjectionMetricsInitialiser : IHostedService
{
    /// <summary>Resolving the parameter is the whole job; the guard is the read CS9113 asks for.</summary>
    public ProjectionMetricsInitialiser(ProjectionMetrics projection) => ArgumentNullException.ThrowIfNull(projection);

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
