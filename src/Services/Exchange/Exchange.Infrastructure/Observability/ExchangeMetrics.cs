using System.Diagnostics.Metrics;
using Exchange.Application.Flows;
using Microsoft.Extensions.Logging;

namespace Exchange.Infrastructure.Observability;

/// <summary>What the exchange with an ERP has left undone (§13.6), read from the tables, so that a worker that is
/// stopped or faulting hides nothing.</summary>
public sealed class ExchangeMetrics
{
    public const string MeterName = "Exchange.State";

    private static readonly Action<ILogger, string, Exception?> ReadFailed =
        LoggerMessage.Define<string>(
            LogLevel.Error,
            new EventId(1, nameof(ReadFailed)),
            "Exchange gauge {Gauge} read failed. This collection omits it rather than reporting none, " +
            "see ExchangeMetrics.");

    private readonly ExchangeSwitch _exchange;

    private readonly ILogger _logger;

    public ExchangeMetrics(
        IMeterFactory factory,
        IExchangeStats stats,
        ExchangeSwitch exchange,
        ILogger<ExchangeMetrics> logger)
    {
        _exchange = exchange;
        _logger = logger;

        Meter meter = factory.Create(MeterName);
        meter.CreateObservableGauge(
            "exchange.import.stale",
            () => Read("exchange.import.stale", () => Tagged("flow", stats.StaleFlows())),
            unit: "{flow}",
            description: "Flows, a location's stock each its own, last read longer ago than ImportOptions allows.");
        meter.CreateObservableGauge(
            "exchange.import.refusals.open",
            () => Read("exchange.import.refusals.open", () => Tagged("flow", stats.OpenRefusals())),
            unit: "{record}",
            description: "Records of the source an owner refused and has not accepted since.");
        meter.CreateObservableGauge(
            "exchange.export.overdue",
            () => Read("exchange.export.overdue", () => Tagged("waiting", stats.OverdueSales())),
            unit: "{sale}",
            description: "Packed orders, documents and statuses the source should have been told of by now.");
        meter.CreateObservableGauge(
            "exchange.export.refused",
            () => Read("exchange.export.refused", () => [new(stats.RefusedDocuments())]),
            unit: "{document}",
            description: "Documents, or statuses of them, the source refused and no person has dealt with.");
    }

    /// <summary>Contained, since the collector abandons its pass on an exception (§13.6).</summary>
    private List<Measurement<int>> Read(string gauge, Func<List<Measurement<int>>> read)
    {
        // Where no ERP is named nothing below moves (ADR-368), so what stands from before is no news.
        if (!_exchange.On)
            return [];

        try
        {
            return read();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ReadFailed(_logger, gauge, exception);
            return [];
        }
    }

    private static List<Measurement<int>> Tagged(string tag, IReadOnlyList<Counted> counted) =>
        [.. counted.Select(c => new Measurement<int>(c.Found, new KeyValuePair<string, object?>(tag, c.What)))];
}
