using System.Diagnostics.Metrics;

namespace Exchange.Infrastructure.Export;

/// <summary>What the connector answers each sale with, and how long it takes (§13.3, ADR-370).</summary>
public sealed class ExportMetrics
{
    public const string MeterName = "Exchange.Export";

    private static readonly InstrumentAdvice<double> DurationBuckets = new()
    {
        HistogramBucketBoundaries = [0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 20, 45]
    };

    private readonly Histogram<double> _duration;

    public ExportMetrics(IMeterFactory factory)
    {
        Meter meter = factory.Create(MeterName);
        _duration = meter.CreateHistogram<double>(
            "exchange.export.call.duration",
            unit: "s",
            description: "One document or status handed to the connector, by how it ended.",
            tags: null,
            advice: DurationBuckets);
    }

    public void Ended(bool status, string outcome, TimeSpan elapsed) =>
        _duration.Record(
            elapsed.TotalSeconds,
            new KeyValuePair<string, object?>("kind", status ? "status" : "document"),
            new KeyValuePair<string, object?>("outcome", outcome));
}
