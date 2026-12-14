using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>How an order's total is made up, and the one place it is added up (ADR-337, ADR-339).</summary>
/// <param name="Subtotal">The lines, before any discount and any tax added to them.</param>
/// <param name="Tax">The lines' and the charges', inside what they cost where the prices include it.</param>
/// <param name="Discounts">Off the lines and the charges; null from an older outbox row, as the charges are.</param>
/// <param name="Charges">The charges, before any discount.</param>
public sealed record OrderBreakdown(
    Money Subtotal,
    Money Tax,
    bool PricesIncludeTax,
    Money? Discounts = null,
    Money? Charges = null)
{
    /// <summary>What the lines come to at these amounts beside these charges, the tax on each rounded on its own.
    /// </summary>
    public static OrderBreakdown Of(
        string currency,
        bool pricesIncludeTax,
        IEnumerable<(Money Amount, Money Discount, TaxRate Tax)> lines,
        IEnumerable<OrderCharge> charges)
    {
        Money subtotal = Money.Zero(currency);
        Money tax = Money.Zero(currency);
        Money discounts = Money.Zero(currency);
        Money charged = Money.Zero(currency);
        foreach (var (amount, discount, rate) in lines)
        {
            subtotal += amount;
            discounts += discount;
            tax += rate.On(amount - discount, pricesIncludeTax);
        }

        foreach (OrderCharge charge in charges)
        {
            charged += charge.Amount;
            discounts += charge.DiscountAmount;
            tax += charge.TaxAmount;
        }

        return new OrderBreakdown(subtotal, tax, pricesIncludeTax, discounts, charged);
    }

    /// <summary>What the customer pays. A method, so that the outbox does not write it as a member.</summary>
    public Money Total()
    {
        Money none = Money.Zero(Subtotal.Currency);
        Money net = Subtotal + (Charges ?? none) - (Discounts ?? none);
        return PricesIncludeTax ? net : net + Tax;
    }
}
