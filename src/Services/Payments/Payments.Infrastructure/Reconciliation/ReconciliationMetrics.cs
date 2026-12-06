using System.Diagnostics.Metrics;

namespace Payments.Infrastructure.Reconciliation;

/// <summary>What the reconciliation loop asked and found (ADR-252).</summary>
/// <remarks>Tagged by channel and outcome, never by order, so §13.3's cardinality rule holds.</remarks>
public sealed class ReconciliationMetrics
{
    public const string MeterName = "Payments.Reconciliation";

    /// <summary>The age at which a payment still pending has outlived every wait an order has for it (§13.6).</summary>
    public static readonly TimeSpan Overdue = TimeSpan.FromHours(1);

    // Minute-scale bounds, where the SDK's defaults stop short of three hours; Overdue is one, so a rule reads it.
    private static readonly InstrumentAdvice<double> AgeBuckets = new()
    {
        HistogramBucketBoundaries = [120, 300, 600, 900, 1800, Overdue.TotalSeconds, 7200, 14400, 43200, 86400]
    };

    private readonly Counter<long> _checks;
    private readonly Histogram<double> _pendingAge;

    public ReconciliationMetrics(IMeterFactory factory)
    {
        Meter meter = factory.Create(MeterName);
        _checks = meter.CreateCounter<long>(
            "payments.reconciliation",
            unit: "{check}",
            description: "Payments a provider was asked about, by what the check came to.");
        _pendingAge = meter.CreateHistogram<double>(
            "payments.reconciliation.pending.age",
            unit: "s",
            description: "How long a payment had been pending when it was checked.",
            tags: null,
            advice: AgeBuckets);
    }

    public void Checked(string channel, string outcome) =>
        _checks.Add(
            1,
            new KeyValuePair<string, object?>("channel", channel),
            new KeyValuePair<string, object?>("outcome", outcome));

    public void PendingFor(string channel, TimeSpan age) =>
        _pendingAge.Record(age.TotalSeconds, new KeyValuePair<string, object?>("channel", channel));
}
