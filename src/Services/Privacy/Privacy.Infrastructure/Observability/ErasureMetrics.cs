using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace Privacy.Infrastructure.Observability;

/// <summary>The gauges that make a holder's silence visible: requests overdue, and who has given no answer that
/// counts (ADR-092).</summary>
public sealed class ErasureMetrics
{
    /// <summary>The outbox gauges' meter, which §13.2's service prefix covers.</summary>
    public const string MeterName = "Privacy.Outbox";

    // CA1848 (ADR-019), as OutboxMetrics does.
    private static readonly Action<ILogger, Exception?> GaugeReadFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(1, nameof(GaugeReadFailed)),
            "Erasure gauge read failed. This collection omits the gauge rather than reporting none, " +
            "see ErasureMetrics.");

    public ErasureMetrics(IMeterFactory factory, IErasureStats stats, ILogger<ErasureMetrics> logger)
    {
        Meter meter = factory.Create(MeterName);

        // Always one measurement, zero included, so that none overdue reads as a value and not as no data.
        meter.CreateObservableGauge(
            "privacy.erasure.overdue",
            () => Total(stats, logger),
            unit: "{request}",
            description: "Erasure requests past their due time with a holder not yet counted.");

        // Only holders missing from something, so an absent series is none missing or a failed read, which
        // GaugeReadFailed logs; the name is a closed set.
        meter.CreateObservableGauge(
            "privacy.erasure.overdue.missing",
            () => PerResponder(stats, logger),
            unit: "{request}",
            description: "Overdue erasure requests with no answer that counts from a holder, by holder.");
    }

    /// <summary>Contained, since the collector abandons its pass on an exception (§13.6).</summary>
    private static List<Measurement<int>> Total(IErasureStats stats, ILogger logger)
    {
        try
        {
            return [new(stats.OverdueCount())];
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            GaugeReadFailed(logger, exception);
            return [];
        }
    }

    private static List<Measurement<int>> PerResponder(IErasureStats stats, ILogger logger)
    {
        try
        {
            return
            [
                .. stats.OverdueMissingByResponder()
                    .Select(pair =>
                        new Measurement<int>(
                            pair.Value,
                            new KeyValuePair<string, object?>("responder", pair.Key)))
            ];
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            GaugeReadFailed(logger, exception);
            return [];
        }
    }
}
