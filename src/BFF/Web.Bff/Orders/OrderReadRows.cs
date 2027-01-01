// Removed with: Ordering
namespace Web.Bff.Orders;

/// <summary>One <c>bff.Orders</c> row as the read selects it; the customer is the query's, never read back.</summary>
public sealed record OrderReadRow
{
    public Guid OrderId { get; init; }

    public string? Currency { get; init; }

    public decimal? TotalAmount { get; init; }

    public DateTimeOffset? PlacedAt { get; init; }

    public DateTimeOffset? ConfirmedAt { get; init; }

    public DateTimeOffset? DispatchedAt { get; init; }

    public DateTimeOffset? DeliveredAt { get; init; }

    public DateTimeOffset? CancelledAt { get; init; }

    public string? CancelOutcome { get; init; }

    public DateTimeOffset? AuthorisedAt { get; init; }

    public decimal? AuthorisedAmount { get; init; }

    public DateTimeOffset? RefundedAt { get; init; }

    public decimal? RefundedAmount { get; init; }

    public string? PaymentCurrency { get; init; }

    public string? TrackingNumber { get; init; }

    /// <summary>Selected by the detail alone; the list reads it as null.</summary>
    public string? PaymentActionKind { get; init; }

    public DateTimeOffset? PaymentActionExpiresAt { get; init; }

    /// <summary>The detail's alone, as the two above are.</summary>
    public decimal? AuthorisationAmount { get; init; }

    public DateTimeOffset? PackedAt { get; init; }

    public DateTimeOffset? ReceiptIssuedAt { get; init; }

    public int? Revision { get; init; }

    public DateTimeOffset? PriceHeldUntil { get; init; }

    /// <summary>A <see cref="StoredRepricing"/> as JSON, or null while the placement's prices stand.</summary>
    public string? Repricing { get; init; }

    /// <summary>A <see cref="StoredBreakdown"/> as JSON, or null where the row cannot say.</summary>
    public string? Breakdown { get; init; }

    public DateTimeOffset FirstSeenAt { get; init; }

    public DateTimeOffset AsOf { get; init; }
}

/// <summary>One <c>bff.OrderLines</c> row with the name <c>bff.Products</c> holds for it, if any.</summary>
public sealed record OrderLineReadRow
{
    public Guid OrderId { get; init; }

    public int LineNumber { get; init; }

    /// <summary>Selected by the detail alone, as every nullable member but the name is; the list reads each as null.
    /// </summary>
    public Guid? LineId { get; init; }

    public Guid ProductId { get; init; }

    public string? Unit { get; init; }

    public decimal? OrderedQuantity { get; init; }

    public decimal Quantity { get; init; }

    public decimal UnitPrice { get; init; }

    public decimal? DiscountAmount { get; init; }

    public decimal? TaxAmount { get; init; }

    public decimal? TaxRate { get; init; }

    public string? ProductName { get; init; }
}

/// <summary>The open price proposal; its lines stay JSON, so one that changes no line's price still reads as a row
/// (ADR-416).</summary>
public sealed record OrderPriceProposalReadRow
{
    public Guid ProposalId { get; init; }

    public required string Currency { get; init; }

    public decimal HeldTotalAmount { get; init; }

    public decimal TotalAmount { get; init; }

    public decimal HeldAuthorisationAmount { get; init; }

    public decimal AuthorisationAmount { get; init; }

    public DateTimeOffset ExpiresAt { get; init; }

    public required string Lines { get; init; }
}

/// <summary>One line a pending proposal would change, carrying the proposal's own facts beside it (ADR-335).</summary>
public sealed record OrderProposalReadRow
{
    public Guid ProposalId { get; init; }

    public required string Currency { get; init; }

    public decimal TotalAmount { get; init; }

    public DateTimeOffset ProposedAt { get; init; }

    public DateTimeOffset ExpiresAt { get; init; }

    public decimal? SupplementAmount { get; init; }

    public int? SupplementSequence { get; init; }

    public DateTimeOffset? PaymentExpiresAt { get; init; }

    public int LineNumber { get; init; }

    public Guid ProductId { get; init; }

    public string? Unit { get; init; }

    public decimal CurrentQuantity { get; init; }

    public decimal Quantity { get; init; }

    public decimal UnitPrice { get; init; }

    public Guid? ReplacesProductId { get; init; }

    public string? ProductName { get; init; }
}
