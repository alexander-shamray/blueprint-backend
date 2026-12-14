using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.QuoteOrder;

/// <summary>An order's whole breakdown, every amount in <paramref name="Currency"/> (ADR-345).</summary>
/// <param name="Subtotal">The lines, before any discount and any tax added to them.</param>
/// <param name="Discount">Off the lines and the charges together, a positive amount.</param>
/// <param name="Tax">Already in the amounts where <paramref name="PricesIncludeTax"/>, and added to them else.</param>
/// <param name="UpperBound">The most the order may be charged: each line at its own bound (ADR-315).</param>
public sealed record OrderQuote(
    string Currency,
    bool PricesIncludeTax,
    IReadOnlyList<QuotedLine> Lines,
    IReadOnlyList<QuotedCharge> Charges,
    decimal Subtotal,
    decimal Discount,
    decimal ChargesTotal,
    decimal Tax,
    decimal Total,
    decimal UpperBound)
{
    internal static OrderQuote Of(Order order) =>
        new(
            order.Total.Currency,
            order.PricesIncludeTax,
            [.. order.Lines.Select(l => new QuotedLine(
                l.ProductId.Value,
                l.ProductName,
                l.Unit,
                l.Quantity,
                l.UnitPrice.Amount,
                l.LineTotal.Amount,
                l.DiscountAmount.Amount,
                l.TaxAmount.Amount,
                l.Tax.Rate))],
            [.. order.Charges.Select(c => new QuotedCharge(
                c.Id.Value,
                c.Amount.Amount,
                c.DiscountAmount.Amount,
                c.TaxAmount.Amount,
                c.Tax.Rate))],
            order.Subtotal.Amount,
            order.DiscountTotal.Amount,
            order.ChargesTotal.Amount,
            order.TaxTotal.Amount,
            order.Total.Amount,
            order.AuthorisationAmount.Amount);
}

/// <summary>One line a product, a repeated one merged as the order merges it.</summary>
/// <param name="ProductName">Null where no event that names it has reached Ordering (ADR-333).</param>
/// <param name="Unit">A <c>UnitsOfMeasure</c> code, the quantity's and the unit price's (ADR-268).</param>
/// <param name="LineTotal">Before <paramref name="Discount"/> and any tax added to it.</param>
public sealed record QuotedLine(
    Guid ProductId,
    string? ProductName,
    string Unit,
    decimal Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    decimal Discount,
    decimal Tax,
    decimal TaxRate);

/// <param name="Kind">An open code for what it is, such as <c>delivery</c> or <c>tip</c> (ADR-339).</param>
/// <param name="Amount">Before <paramref name="Discount"/> and any tax added to it.</param>
public sealed record QuotedCharge(string Kind, decimal Amount, decimal Discount, decimal Tax, decimal TaxRate);
