using Common.Domain;

namespace Ordering.Domain.Common;

/// <summary>The category a product is taxed in and the rate it had when the line was priced (ADR-337).</summary>
public sealed record TaxRate
{
    /// <summary>The most decimal places a rate has, which its column holds.</summary>
    public const int DecimalPlaces = 6;

    public const int CategoryMaxLength = 50;

    /// <summary>What every line bears where the deployment configures no table.</summary>
    public static readonly TaxRate None = new(null, 0m);

    /// <summary>Null where no table was configured, or on a line older than the column.</summary>
    public string? Category { get; }

    public decimal Rate { get; }

    private TaxRate(string? category, decimal rate)
    {
        Category = category;
        Rate = rate;
    }

    public static TaxRate Of(string? category, decimal rate)
    {
        if (category is not null && !IsCategory(category))
            throw new DomainException("A tax category is lower-case ASCII letters, digits and hyphens.");
        if (rate is < 0m or > 1m || decimal.Round(rate, DecimalPlaces) != rate)
            throw new DomainException($"A tax rate is from zero to one, to {DecimalPlaces} decimal places.");
        if (category is null && rate != 0m)
            throw new DomainException("A tax rate above zero is a category's.");

        return new TaxRate(category, rate);
    }

    /// <summary>Lower case alone, so a table and a product cannot spell one category two ways.</summary>
    public static bool IsCategory(string code) =>
        code.Length is > 0 and <= CategoryMaxLength
        && code.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    /// <summary>The platform's one tax amount, rounded per line by <see cref="Money"/> (ADR-067, ADR-337).</summary>
    /// <param name="amount">What the line costs, tax in it or not.</param>
    /// <param name="included">Whether the tax is part of that amount rather than added to it.</param>
    public Money On(Money amount, bool included) =>
        Money.Of(included ? amount.Amount * Rate / (1m + Rate) : amount.Amount * Rate, amount.Currency);
}
