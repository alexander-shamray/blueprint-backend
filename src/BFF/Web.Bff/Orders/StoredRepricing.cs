// Removed with: Ordering
namespace Web.Bff.Orders;

/// <summary>What <c>bff.Orders.Repricing</c> holds: an <c>OrderRepriced</c>'s amounts beside its total, and its lines
/// (ADR-416).</summary>
/// <remarks>The read lays the amounts over the placement's <see cref="StoredBreakdown"/>, whose charges and tax
/// treatment stand: the event says neither, and it may arrive first.</remarks>
public sealed record StoredRepricing(
    decimal Subtotal,
    decimal Discount,
    decimal Charges,
    decimal Tax,
    IReadOnlyList<StoredRepricedLine> Lines);

/// <summary>One line's new price, found by the line's id.</summary>
public sealed record StoredRepricedLine(Guid LineId, decimal UnitPrice, decimal DiscountAmount, decimal TaxAmount);

/// <summary>One line of a price proposal as <c>bff.OrderPriceProposals.Lines</c> holds it.</summary>
public sealed record StoredProposedPrice(Guid LineId, Guid ProductId, decimal HeldUnitPrice, decimal UnitPrice);
