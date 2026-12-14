using System.Diagnostics.Metrics;
using Ordering.Domain.Common;

namespace Ordering.Application.Orders;

/// <summary>§13.3's business instruments, recorded by §6.6's projection after commit, never by a handler.</summary>
/// <remarks>Not in Common.Application, because <c>Placed</c> takes a domain <see cref="Money"/> (§13.3).</remarks>
public sealed class OrderMetrics
{
    /// <summary>The product names no tax category (ADR-340).</summary>
    public const string Uncategorised = "uncategorised";

    /// <summary>The product names a tax category the deployment's table has no rate for (ADR-340).</summary>
    public const string Unrated = "unrated";

    private readonly Counter<long> _placed;
    private readonly Counter<long> _cancelled;
    private readonly Histogram<double> _value;
    private readonly Histogram<double> _fulfilmentSeconds;
    private readonly Counter<long> _linesTaxedByDefault;

    public OrderMetrics(IMeterFactory factory)
    {
        Meter meter = factory.Create("Ordering.Orders");

        _placed = meter.CreateCounter<long>(
            "orders.placed",
            unit: "{order}",
            description: "Orders successfully placed.");
        _cancelled = meter.CreateCounter<long>("orders.cancelled", unit: "{order}");
        _value = meter.CreateHistogram<double>(
            "orders.value",
            description: "The order total, in the currency its tag names.");
        _fulfilmentSeconds = meter.CreateHistogram<double>(
            "orders.fulfilment.duration",
            unit: "s",
            description: "Placed to confirmed.");
        _linesTaxedByDefault = meter.CreateCounter<long>(
            "orders.lines.taxed_by_default",
            unit: "{line}",
            description: "Lines placed at the default tax category, by why their product's own was not used.");
    }

    public void Placed(Money total)
    {
        _placed.Add(1, new KeyValuePair<string, object?>("currency", total.Currency));
        _value.Record((double)total.Amount, new KeyValuePair<string, object?>("currency", total.Currency));
    }

    /// <summary>Tagged with a <c>CancellationReasons</c> code, a bounded set, never an id (§13.3).</summary>
    public void Cancelled(string reason) =>
        _cancelled.Add(1, new KeyValuePair<string, object?>("reason", reason));

    public void Fulfilled(TimeSpan placedToConfirmed) =>
        _fulfilmentSeconds.Record(placedToConfirmed.TotalSeconds);

    /// <param name="reason"><see cref="Uncategorised"/> or <see cref="Unrated"/>, never a category (§13.3).</param>
    public void LinesTaxedByDefault(int lines, string reason) =>
        _linesTaxedByDefault.Add(lines, new KeyValuePair<string, object?>("reason", reason));
}
