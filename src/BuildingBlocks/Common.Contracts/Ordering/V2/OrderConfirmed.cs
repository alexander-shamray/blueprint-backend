namespace Common.Contracts.Ordering.V2;

/// <summary>A decimal quantity (ADR-282), and no address or free-text personal data (ADR-035, §11.7).</summary>
public sealed record OrderConfirmed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required Guid CustomerId { get; init; }

    public required decimal TotalAmount { get; init; }

    public required string Currency { get; init; }

    /// <summary>The lines, before any tax added to them; absent from an older publisher, as the two below are
    /// (ADR-337).</summary>
    public decimal? SubtotalAmount { get; init; }

    /// <summary>Every line's tax: part of the subtotal, or added to it to make the total.</summary>
    public decimal? TaxAmount { get; init; }

    public bool? PricesIncludeTax { get; init; }

    public required IReadOnlyList<ConfirmedLine> Lines { get; init; }

    /// <summary>The requests the customer was already erased under when the order was placed (ADR-099).</summary>
    public required IReadOnlyList<Guid> ErasedUnder { get; init; }
}

public sealed record ConfirmedLine(Guid LineId, Guid ProductId, string Unit, decimal Quantity, decimal UnitPrice)
{
    /// <summary>The name the product had when the line was priced (ADR-337).</summary>
    public string? ProductName { get; init; }

    /// <summary>Absent where the deployment taxes nothing, or from an older publisher.</summary>
    public string? TaxCategory { get; init; }

    /// <summary>The category's rate when the line was priced, from zero to one.</summary>
    public decimal? TaxRate { get; init; }

    /// <summary>The line's tax, part of its amount where the order's prices include it.</summary>
    public decimal? TaxAmount { get; init; }
}
