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

    /// <summary>The lines, before any discount and any tax added to them; absent from an older publisher, as the five
    /// below are (ADR-337, ADR-339).</summary>
    public decimal? SubtotalAmount { get; init; }

    /// <summary>What is off the lines and the charges together, a positive amount.</summary>
    public decimal? DiscountAmount { get; init; }

    /// <summary>The charges together, before any discount.</summary>
    public decimal? ChargesAmount { get; init; }

    /// <summary>Every line's and charge's tax: part of what they cost, or added to it to make the total.</summary>
    public decimal? TaxAmount { get; init; }

    public bool? PricesIncludeTax { get; init; }

    /// <summary>What the order costs beside its lines, one of a kind at most.</summary>
    public IReadOnlyList<ProposedCharge>? Charges { get; init; }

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

    /// <summary>What is off the line's amount as proposed; absent from an older publisher (ADR-339).</summary>
    public decimal? DiscountAmount { get; init; }

    /// <summary>On the line's amount less its discount, part of it where the order's prices include it.</summary>
    public decimal? TaxAmount { get; init; }
}

/// <summary>A charge of the order, which the proposal leaves as it is (ADR-339).</summary>
/// <param name="Kind">An open code saying what it is for, such as <c>delivery</c>.</param>
/// <param name="Amount">Before any discount, and before tax where the order's prices exclude it.</param>
/// <param name="TaxCategory">Absent where the deployment taxes nothing.</param>
/// <param name="TaxAmount">On the amount less its discount, part of it where the order's prices include it.</param>
public sealed record ProposedCharge(
    string Kind,
    decimal Amount,
    decimal DiscountAmount,
    string? TaxCategory,
    decimal TaxRate,
    decimal TaxAmount);
