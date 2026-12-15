using System.Diagnostics.Metrics;
using Receipts.Domain.Documents;

namespace Receipts.Infrastructure.Fiscal;

/// <summary>How the fiscal channel answers, and how receipts end (§13.3, ADR-357).</summary>
public sealed class FiscalMetrics
{
    public const string MeterName = "Receipts.Fiscal";

    /// <summary>No answer inside the budget, none yet, or one the protocol does not give.</summary>
    public const string Unavailable = "unavailable";

    private static readonly InstrumentAdvice<double> DurationBuckets = new()
    {
        HistogramBucketBoundaries = [0.1, 0.25, 0.5, 1, 2.5, 5, 10, 20]
    };

    private readonly Histogram<double> _duration;

    private readonly Counter<long> _ended;

    public FiscalMetrics(IMeterFactory factory)
    {
        Meter meter = factory.Create(MeterName);
        _duration = meter.CreateHistogram<double>(
            "receipts.fiscal.duration",
            unit: "s",
            description: "One call to the fiscal channel with its retries, by outcome.",
            tags: null,
            advice: DurationBuckets);
        _ended = meter.CreateCounter<long>(
            "receipts.ended",
            unit: "{receipt}",
            description: "Receipts issued, refused or given up.");
    }

    public void Answered(string outcome, TimeSpan elapsed) =>
        _duration.Record(elapsed.TotalSeconds, new KeyValuePair<string, object?>("outcome", outcome));

    public void Ended(ReceiptState state) =>
        _ended.Add(1, new KeyValuePair<string, object?>("outcome", Tag(state)));

    public static string Tag(ReceiptState state) => state switch
    {
        ReceiptState.Issued => "issued",
        ReceiptState.Refused => "refused",
        ReceiptState.Abandoned => "abandoned",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "A pending receipt has not ended.")
    };
}
