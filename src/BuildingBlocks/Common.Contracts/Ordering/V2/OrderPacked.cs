namespace Common.Contracts.Ordering.V2;

/// <summary>The order's content is final: Shipping creates its shipment on this (ADR-314).</summary>
/// <remarks>No address or free-text personal data (ADR-035, §11.7).</remarks>
public sealed record OrderPacked : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>The order's last revision; zero for an order never amended.</summary>
    public required int Revision { get; init; }

    public required decimal TotalAmount { get; init; }

    public required string Currency { get; init; }

    public required IReadOnlyList<PackedLine> Lines { get; init; }

    /// <summary>The requests the customer was already erased under when the order was placed (ADR-099).</summary>
    public required IReadOnlyList<Guid> ErasedUnder { get; init; }
}

/// <summary>A line as packed: <c>OrderedQuantity</c> is what was asked for, <c>Quantity</c> what goes.</summary>
public sealed record PackedLine(
    Guid LineId,
    Guid ProductId,
    string Unit,
    decimal OrderedQuantity,
    decimal Quantity,
    decimal UnitPrice);
