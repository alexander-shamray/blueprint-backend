using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>How an order's total is made up, and the one place it is added up (ADR-337).</summary>
/// <param name="Subtotal">The lines, before any tax added to them.</param>
/// <param name="Tax">Part of <paramref name="Subtotal"/> where the prices include it, on top of it otherwise.</param>
public sealed record OrderBreakdown(Money Subtotal, Money Tax, bool PricesIncludeTax)
{
    /// <summary>What the lines come to at these amounts, each line's tax rounded on its own.</summary>
    public static OrderBreakdown Of(
        string currency,
        bool pricesIncludeTax,
        IEnumerable<(Money Amount, TaxRate Tax)> lines)
    {
        Money subtotal = Money.Zero(currency);
        Money tax = Money.Zero(currency);
        foreach (var (amount, rate) in lines)
        {
            subtotal += amount;
            tax += rate.On(amount, pricesIncludeTax);
        }

        return new OrderBreakdown(subtotal, tax, pricesIncludeTax);
    }

    /// <summary>What the customer pays. A method, so that the outbox does not write it as a member.</summary>
    public Money Total() => PricesIncludeTax ? Subtotal : Subtotal + Tax;
}
