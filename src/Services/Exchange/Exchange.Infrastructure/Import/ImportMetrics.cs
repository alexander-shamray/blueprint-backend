using System.Diagnostics.Metrics;
using Exchange.Application.Flows;
using Exchange.Domain.Flows;

namespace Exchange.Infrastructure.Import;

/// <summary>What the import flows move, and how long a page of one takes (§13.3, ADR-368).</summary>
public sealed class ImportMetrics
{
    public const string MeterName = "Exchange.Import";

    private static readonly InstrumentAdvice<double> DurationBuckets = new()
    {
        HistogramBucketBoundaries = [0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60, 120]
    };

    private readonly Counter<long> _records;

    private readonly Histogram<double> _duration;

    public ImportMetrics(IMeterFactory factory)
    {
        Meter meter = factory.Create(MeterName);
        _records = meter.CreateCounter<long>(
            "exchange.import.records",
            unit: "{record}",
            description: "Records handed to their owner, or refused before one was asked, by what became of them.");
        _duration = meter.CreateHistogram<double>(
            "exchange.import.page.duration",
            unit: "s",
            description: "One page read from the connector and handed over, by how it ended.",
            tags: null,
            advice: DurationBuckets);
    }

    public void Handed(FlowKind flow, long applied, long unchanged, long refused)
    {
        Count(flow, "applied", applied);
        Count(flow, "unchanged", unchanged);
        Count(flow, "refused", refused);
    }

    public void Ended(FlowKind flow, PageEnd end, TimeSpan elapsed) =>
        _duration.Record(
            elapsed.TotalSeconds,
            new KeyValuePair<string, object?>("flow", FlowNames.Of(flow)),
            new KeyValuePair<string, object?>("outcome", Tag(end)));

    private void Count(FlowKind flow, string outcome, long records)
    {
        if (records > 0)
        {
            _records.Add(
                records,
                new KeyValuePair<string, object?>("flow", FlowNames.Of(flow)),
                new KeyValuePair<string, object?>("outcome", outcome));
        }
    }

    private static string Tag(PageEnd end) => end switch
    {
        PageEnd.Taken => "taken",
        PageEnd.CursorLost => "cursor_lost",
        _ => "failed"
    };
}
