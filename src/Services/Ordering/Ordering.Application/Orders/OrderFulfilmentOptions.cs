namespace Ordering.Application.Orders;

/// <summary>Whether a confirmed order waits for <c>MarkOrderPacked</c>; off, confirming packs it (ADR-314).</summary>
public sealed class OrderFulfilmentOptions
{
    public const string SectionName = "Ordering:Fulfilment";

    public bool PackingStep { get; set; }
}
