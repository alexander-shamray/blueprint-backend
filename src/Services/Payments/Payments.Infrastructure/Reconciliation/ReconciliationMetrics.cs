using System.Diagnostics.Metrics;

namespace Payments.Infrastructure.Reconciliation;

/// <summary>What the reconciliation loop asked and found (ADR-251).</summary>
/// <remarks>Tagged by channel and outcome, never by order, so §13.3's cardinality rule holds.</remarks>
public sealed class ReconciliationMetrics
{
    public const string MeterName = "Payments.Reconciliation";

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
            description: "How long a payment had been pending when it was checked.");
    }

    public void Checked(string channel, string outcome) =>
        _checks.Add(
            1,
            new KeyValuePair<string, object?>("channel", channel),
            new KeyValuePair<string, object?>("outcome", outcome));

    public void PendingFor(string channel, TimeSpan age) =>
        _pendingAge.Record(age.TotalSeconds, new KeyValuePair<string, object?>("channel", channel));
}
