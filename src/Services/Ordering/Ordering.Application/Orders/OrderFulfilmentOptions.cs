namespace Ordering.Application.Orders;

/// <summary>How a confirmed order is packed.</summary>
public sealed class OrderFulfilmentOptions
{
    public const string SectionName = "Ordering:Fulfilment";

    /// <summary>Whether a confirmed order waits for <c>MarkOrderPacked</c>; off, confirming packs it (ADR-314).
    /// </summary>
    public bool PackingStep { get; set; }

    /// <summary>How long a packer's claim outlives the last time they took it or amended the order (ADR-330).</summary>
    public TimeSpan ClaimTimeout { get; set; } = TimeSpan.FromMinutes(30);
}
