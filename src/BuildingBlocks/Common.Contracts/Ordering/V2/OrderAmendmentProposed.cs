namespace Common.Contracts.Ordering.V2;

/// <summary>An amendment the customer has to agree to was put to them; the order has not changed (ADR-335).</summary>
/// <remarks>An order has at most one open, which an <see cref="OrderAmendmentAccepted"/> or an
/// <see cref="OrderAmendmentClosed"/> ends. No customer identity, address or free-text personal data (ADR-035,
/// §11.7).</remarks>
public sealed record OrderAmendmentProposed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>The id of the amendment it was made from, unique within its order.</summary>
    public required Guid ProposalId { get; init; }

    /// <summary>What the order would come to.</summary>
    public required decimal TotalAmount { get; init; }

    public required decimal HeldAmount { get; init; }

    public required string Currency { get; init; }

    /// <summary>The lines, before any tax added to them; absent from an older publisher, as the two below are
    /// (ADR-337).</summary>
    public decimal? SubtotalAmount { get; init; }

    /// <summary>Every line's tax: part of the subtotal, or added to it to make the total.</summary>
    public decimal? TaxAmount { get; init; }

    public bool? PricesIncludeTax { get; init; }

    /// <summary>When the customer can no longer accept it.</summary>
    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Every line as the order would hold it, those the proposal leaves alone included.</summary>
    public required IReadOnlyList<ProposedLine> Lines { get; init; }
}

/// <summary>A line as proposed: <c>CurrentQuantity</c> is held now, zero on one the proposal would add.</summary>
/// <param name="ReplacesLineId">The line it goes in place of, if any, which is in the same list.</param>
public sealed record ProposedLine(
    Guid LineId,
    Guid ProductId,
    string Unit,
    decimal CurrentQuantity,
    decimal Quantity,
    decimal UnitPrice,
    Guid? ReplacesLineId)
{
    /// <summary>The name the product had when the line was priced (ADR-337).</summary>
    public string? ProductName { get; init; }

    /// <summary>Absent where the deployment taxes nothing, or from an older publisher.</summary>
    public string? TaxCategory { get; init; }

    /// <summary>The category's rate when the line was priced, from zero to one.</summary>
    public decimal? TaxRate { get; init; }

    /// <summary>The line's tax, on what it would cost and part of that where the order's prices include it.</summary>
    public decimal? TaxAmount { get; init; }
}
