using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace Common.Infrastructure.Processes;

/// <summary>§13.6's one gauge for a stuck process, whichever service keeps it (ADR-277).</summary>
/// <remarks>Built eagerly by each service's <c>MetricsInitialiser</c>, as §13.6's outbox gauges are.</remarks>
public sealed class ProcessMetrics
{
    /// <summary>On a shared meter, so no service names one and §13.2 exports it for any host.</summary>
    public const string MeterName = "Commerce.Processes";

    // CA1848 (ADR-019), as OutboxMetrics does.
    private static readonly Action<ILogger, string, Exception?> GaugeReadFailed =
        LoggerMessage.Define<string>(
            LogLevel.Error,
            new EventId(1, nameof(GaugeReadFailed)),
            "Overdue gauge read failed for process {Process}. This collection omits every state of it " +
            "rather than reporting some, see ProcessMetrics.");

    public ProcessMetrics(
        IMeterFactory factory,
        IEnumerable<IProcessStats> processes,
        ILogger<ProcessMetrics> logger)
    {
        Meter meter = factory.Create(MeterName);
        IProcessStats[] watched = [.. processes];

        // The time past the limit and not the age, so one rule compares every state of every process with zero.
        meter.CreateObservableGauge(
            "business.process.overdue",
            () => watched.SelectMany(process => PerState(process, logger)),
            unit: "s",
            description: "How far past its state's limit the longest-waiting instance is, by process and state.");
    }

    /// <summary>One measurement per declared state, contained since the collector abandons its pass on an
    /// exception (§13.6).</summary>
    private static List<Measurement<double>> PerState(IProcessStats process, ILogger logger)
    {
        List<Measurement<double>> measurements = [];

        try
        {
            foreach ((string state, TimeSpan limit) in process.Limits)
            {
                measurements.Add(
                    new Measurement<double>(
                        Math.Max(0, process.OldestAgeSeconds(state) - limit.TotalSeconds),
                        new KeyValuePair<string, object?>("process", process.Process),
                        new KeyValuePair<string, object?>("state", state)));
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Every state is dropped: one missing beside its neighbours' zeros reads as healthy, not as no data.
            GaugeReadFailed(logger, process.Process, exception);
            return [];
        }

        return measurements;
    }
}
