using Common.Domain;
using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>An amount an order costs beside its lines, such as its delivery, reached only through <see cref="Order"/>.
/// </summary>
/// <remarks>Fixed when the order is placed: an amendment moves no charge (ADR-339).</remarks>
public sealed class OrderCharge : Entity<ChargeKind>
{
    /// <summary>Before any discount, and before tax where the order's prices exclude it.</summary>
    public Money Amount { get; private set; }

    /// <summary>What was taken off <see cref="Amount"/>, each with the code saying what it was.</summary>
    public IReadOnlyList<GrantedDiscount> Discounts { get; private set; } = [];

    private decimal _discountAmount;

    public Money DiscountAmount => Money.Of(_discountAmount, Amount.Currency);

    private string? _taxCategory;

    private decimal _taxRate;

    /// <summary>Fixed with the amount, as a line's is (ADR-337).</summary>
    public TaxRate Tax => TaxRate.Of(_taxCategory, _taxRate);

    private decimal _taxAmount;

    /// <summary>The tax on <see cref="Amount"/> less its discount.</summary>
    public Money TaxAmount => Money.Of(_taxAmount, Amount.Currency);

    // EF Core materialisation only (§5.4).
    private OrderCharge() { }

    /// <summary>Internal: only <see cref="Order"/> creates a charge.</summary>
    internal OrderCharge(ChargeItem item)
    {
        Id = item.Kind;
        Amount = item.Amount;
        _taxCategory = item.Tax?.Category;
        _taxRate = item.Tax?.Rate ?? 0m;
    }

    /// <summary>Takes more off, at most what is left; <see cref="ApplyTax"/> follows once all of it is.</summary>
    internal void Discount(string code, Money amount)
    {
        if (amount.Amount > (Amount - DiscountAmount).Amount)
            throw new DomainException("A discount is at most what it is taken off.");

        Discounts = [.. Discounts, new GrantedDiscount(code, amount.Amount)];
        _discountAmount += amount.Amount;
    }

    internal void ApplyTax(bool pricesIncludeTax) =>
        _taxAmount = Tax.On(Amount - DiscountAmount, pricesIncludeTax).Amount;
}
