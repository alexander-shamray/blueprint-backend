namespace Common.Contracts.Ordering.V2;

/// <summary>Version 1 with a decimal quantity (ADR-281), and as free of an address (ADR-035, §11.7).</summary>
public sealed record OrderConfirmed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required Guid CustomerId { get; init; }

    public required decimal TotalAmount { get; init; }

    public required string Currency { get; init; }

    public required IReadOnlyList<ConfirmedLine> Lines { get; init; }

    /// <summary>The requests the customer was already erased under when the order was placed (ADR-099).</summary>
    public required IReadOnlyList<Guid> ErasedUnder { get; init; }
}

public sealed record ConfirmedLine(Guid LineId, Guid ProductId, string Unit, decimal Quantity, decimal UnitPrice);
