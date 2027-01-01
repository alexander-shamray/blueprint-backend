// Removed with: Ordering
namespace Web.Bff.Orders;

/// <summary>What <c>bff.Orders.Breakdown</c> holds: the parts of the total, as one event gave them (ADR-341).</summary>
/// <param name="Revision">The amendment's they came with, null for a placement's; the row's own, or they are of a
/// total it no longer holds.</param>
/// <param name="Total">The total they came with, null where the release before wrote them (ADR-416).</param>
public sealed record StoredBreakdown(
    decimal Subtotal,
    decimal Discount,
    decimal Charges,
    decimal Tax,
    bool PricesIncludeTax,
    IReadOnlyList<StoredCharge> ChargeLines,
    int? Revision,
    decimal? Total = null);

/// <summary>One charge as the column holds it.</summary>
public sealed record StoredCharge(string Kind, decimal Amount, decimal Discount, decimal Tax, decimal TaxRate);
