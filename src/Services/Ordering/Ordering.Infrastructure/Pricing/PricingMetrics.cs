using System.Diagnostics.Metrics;

namespace Ordering.Infrastructure.Pricing;

/// <summary>What a pricing service answered and how long a request waited for it (§13.3, ADR-347).</summary>
public sealed class PricingMetrics
{
    public const string MeterName = "Ordering.Pricing";

    public const string Quoted = "quoted";

    public const string Reserved = "reserved";

    /// <summary>A code the service refuses, which is an answer and not a fault.</summary>
    public const string Refused = "refused";

    /// <summary>No answer inside the budget, or one the protocol does not give.</summary>
    public const string Unavailable = "unavailable";

    private static readonly InstrumentAdvice<double> DurationBuckets = new()
    {
        HistogramBucketBoundaries = [0.025, 0.05, 0.1, 0.25, 0.5, 1, 1.5, 2.5, 5]
    };

    private readonly Histogram<double> _duration;

    private readonly Counter<long> _givenUp;

    public PricingMetrics(IMeterFactory factory)
    {
        Meter meter = factory.Create(MeterName);
        _duration = meter.CreateHistogram<double>(
            "ordering.pricing.duration",
            unit: "s",
            description: "One call to the pricing service with its retries, by outcome.",
            tags: null,
            advice: DurationBuckets);
        _givenUp = meter.CreateCounter<long>(
            "ordering.pricing.reservations.given_up",
            unit: "{reservation}",
            description: "Reservations the pricing service never took the end of, by the call it was owed.");
    }

    public void Answered(string outcome, TimeSpan elapsed) =>
        _duration.Record(elapsed.TotalSeconds, new KeyValuePair<string, object?>("outcome", outcome));

    internal void GaveUp(ReservationCall call) =>
        _givenUp.Add(
            1,
            new KeyValuePair<string, object?>("call", call is ReservationCall.Commit ? "commit" : "release"));
}
