namespace Common.Contracts.Ordering.V2;

/// <summary>Version 1 with a decimal quantity, so a measured product can be ordered (ADR-282).</summary>
public sealed record OrderPlaced : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required Guid CustomerId { get; init; }

    public required decimal TotalAmount { get; init; }

    /// <summary>The most the customer was told they may be charged; the total where no line may grow.</summary>
    public required decimal AuthorisationAmount { get; init; }

    public required string Currency { get; init; }

    public required IReadOnlyList<PlacedLine> Lines { get; init; }

    /// <summary>The requests the customer was already erased under when the order was placed (ADR-099).</summary>
    public required IReadOnlyList<Guid> ErasedUnder { get; init; }
}

/// <summary>The price is of one <c>Unit</c>, a UN/CEFACT code, and the quantity counts them (ADR-268).</summary>
public sealed record PlacedLine(Guid LineId, Guid ProductId, string Unit, decimal Quantity, decimal UnitPrice);
