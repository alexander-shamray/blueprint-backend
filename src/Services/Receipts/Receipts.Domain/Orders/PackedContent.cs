namespace Receipts.Domain.Orders;

/// <summary>What an order came to when it was packed, in Ordering's own figures: nothing here adds one up.</summary>
/// <remarks>A null figure is one an older publisher did not state (ADR-337, ADR-339).</remarks>
public sealed record PackedContent(
    string Currency,
    decimal Total,
    decimal? Subtotal,
    decimal? DiscountTotal,
    decimal? ChargesTotal,
    decimal? TaxTotal,
    bool? PricesIncludeTax,
    IReadOnlyList<PackedLine> Lines,
    IReadOnlyList<PackedCharge> Charges);

/// <summary>A line as packed, with the name and the tax the order kept for it.</summary>
public sealed record PackedLine(
    Guid LineId,
    Guid ProductId,
    string? ProductName,
    string Unit,
    decimal Quantity,
    decimal UnitPrice,
    decimal? DiscountAmount,
    string? TaxCategory,
    decimal? TaxRate,
    decimal? TaxAmount);

/// <summary>What the order cost beside its lines, one of a kind at most (ADR-339).</summary>
public sealed record PackedCharge(
    string Kind,
    decimal Amount,
    decimal DiscountAmount,
    string? TaxCategory,
    decimal TaxRate,
    decimal TaxAmount);
