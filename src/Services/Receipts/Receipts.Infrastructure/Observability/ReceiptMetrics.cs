using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Receipts.Infrastructure.Fiscal;

namespace Receipts.Infrastructure.Observability;

/// <summary>The receipts nobody has issued in time (§13.6), on the fiscal channel's meter.</summary>
public sealed class ReceiptMetrics
{
    private static readonly Action<ILogger, Exception?> OverdueReadFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(1, nameof(OverdueReadFailed)),
            "Overdue-receipt gauge read failed. This collection omits it rather than reporting none, " +
            "see ReceiptMetrics.");

    // Read from the table, so a worker that is stopped or faulting hides nothing.
    public ReceiptMetrics(IMeterFactory factory, IReceiptStats stats, ILogger<ReceiptMetrics> logger) =>
        factory.Create(FiscalMetrics.MeterName).CreateObservableGauge(
            "receipts.overdue",
            () => Overdue(stats, logger),
            unit: "{receipt}",
            description: "Receipts still pending half their give-up age after they fell due.");

    /// <summary>Contained, since the collector abandons its pass on an exception (§13.6).</summary>
    private static List<Measurement<int>> Overdue(IReceiptStats stats, ILogger logger)
    {
        try
        {
            return [new(stats.OverdueCount())];
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            OverdueReadFailed(logger, exception);
            return [];
        }
    }
}
