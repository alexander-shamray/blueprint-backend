using System.Diagnostics.Metrics;

namespace Ordering.Infrastructure.Projections;

/// <summary>How late a changed price reached <c>ordering.ProductPrices</c> (§13.3, ADR-415).</summary>
public sealed class PriceCopyMetrics
{
    public const string MeterName = "Ordering.PriceCopy";

    /// <summary>To an hour, since the alert's two minutes is past where the shared lag bounds end (§13.6).</summary>
    private static readonly InstrumentAdvice<double> LagBuckets = new()
    {
        HistogramBucketBoundaries = [1, 5, 10, 30, 60, 120, 300, 600, 1800, 3600]
    };

    private readonly Histogram<double> _lag;

    public PriceCopyMetrics(IMeterFactory meters)
    {
        Meter meter = meters.Create(MeterName);
        _lag = meter.CreateHistogram<double>(
            "pricing.copy.lag",
            unit: "s",
            description: "A price change's OccurredAt to the commit that moved Ordering's copy.",
            tags: null,
            advice: LagBuckets);
    }

    /// <summary>One price that moved; an age below zero is two clocks apart, and is recorded as zero.</summary>
    public void Changed(TimeSpan age) => _lag.Record(Math.Max(0, age.TotalSeconds));
}
