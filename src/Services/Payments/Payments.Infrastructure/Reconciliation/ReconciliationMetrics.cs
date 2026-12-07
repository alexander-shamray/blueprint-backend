using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Payments.Infrastructure.Observability;

namespace Payments.Infrastructure.Reconciliation;

/// <summary>What the reconciliation loop asked and found (ADR-252), and the refunds left unsettled (ADR-260).</summary>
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

    // CA1848 (ADR-019), as OutboxMetrics does.
    private static readonly Action<ILogger, Exception?> GaugeReadFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(1, nameof(GaugeReadFailed)),
            "Overdue-refund gauge read failed. This collection omits it rather than reporting none, " +
            "see ReconciliationMetrics.");

    private readonly Counter<long> _checks;
    private readonly Histogram<double> _pendingAge;

    public ReconciliationMetrics(IMeterFactory factory, IRefundStats refunds, ILogger<ReconciliationMetrics> logger)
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

        // Read from the table, so a loop switched off or faulting hides no refund. Always one measurement, zero
        // included, and no channel on it: a channel with none overdue would read as a failed read does.
        meter.CreateObservableGauge(
            "payments.refunds.overdue",
            () => OverdueRefunds(refunds, logger),
            unit: "{refund}",
            description: "Refunds a provider accepted and has not settled within the configured age.");
    }

    public void Checked(string channel, string outcome) =>
        _checks.Add(
            1,
            new KeyValuePair<string, object?>("channel", channel),
            new KeyValuePair<string, object?>("outcome", outcome));

    public void PendingFor(string channel, TimeSpan age) =>
        _pendingAge.Record(age.TotalSeconds, new KeyValuePair<string, object?>("channel", channel));

    /// <summary>Contained, since the collector abandons its pass on an exception (§13.6).</summary>
    private static List<Measurement<int>> OverdueRefunds(IRefundStats refunds, ILogger logger)
    {
        try
        {
            return [new(refunds.OverdueCount())];
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            GaugeReadFailed(logger, exception);
            return [];
        }
    }
}
