namespace Common.Contracts.Ordering.V2;

/// <summary>A confirmed order's lines changed: every line and the new total, at a revision (ADR-319).</summary>
/// <remarks>No customer identity, address or free-text personal data (ADR-035, §11.7).</remarks>
public sealed record OrderAmended : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>One above the last; a consumer ignores a revision it has already passed (ADR-319).</summary>
    public required int Revision { get; init; }

    public required decimal TotalAmount { get; init; }

    public required string Currency { get; init; }

    /// <summary>The lines, before any tax added to them; absent from an older publisher, as the two below are
    /// (ADR-337).</summary>
    public decimal? SubtotalAmount { get; init; }

    /// <summary>Every line's tax: part of the subtotal, or added to it to make the total.</summary>
    public decimal? TaxAmount { get; init; }

    public bool? PricesIncludeTax { get; init; }

    public required IReadOnlyList<AmendedLine> Lines { get; init; }
}

/// <summary>A line as amended: <c>OrderedQuantity</c> was asked for, <c>Quantity</c> is held now.</summary>
/// <remarks><c>OrderedQuantity</c> is zero on a line an amendment added (ADR-334).</remarks>
public sealed record AmendedLine(
    Guid LineId,
    Guid ProductId,
    string Unit,
    decimal OrderedQuantity,
    decimal Quantity,
    decimal UnitPrice)
{
    /// <summary>The line this one was packed in place of, if any (ADR-334).</summary>
    public Guid? ReplacesLineId { get; init; }

    /// <summary>The name the product had when the line was priced (ADR-337).</summary>
    public string? ProductName { get; init; }

    /// <summary>Absent where the deployment taxes nothing, or from an older publisher.</summary>
    public string? TaxCategory { get; init; }

    /// <summary>The category's rate when the line was priced, from zero to one.</summary>
    public decimal? TaxRate { get; init; }

    /// <summary>The line's tax, part of its amount where the order's prices include it.</summary>
    public decimal? TaxAmount { get; init; }
}
