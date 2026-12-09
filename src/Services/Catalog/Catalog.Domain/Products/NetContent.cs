using Catalog.Domain.Common;
using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>What one unit of a product holds, by mass or by volume, priced per kilogram or litre (ADR-295).</summary>
/// <remarks><c>default(NetContent)</c> has a null <see cref="Unit"/>, so the aggregate guards against it.</remarks>
public readonly record struct NetContent
{
    public const string Gram = "GRM";

    public const string Kilogram = "KGM";

    public const string Millilitre = "MLT";

    public const string Litre = "LTR";

    /// <summary>The finest an amount may be written, and so its column's scale.</summary>
    public const int DecimalPlaces = 3;

    /// <summary>A hundred thousand of its unit: past it, the figure is a typing slip rather than a pack.</summary>
    public const decimal MaxAmount = 100_000m;

    /// <summary>In <see cref="Unit"/>, positive and within <see cref="DecimalPlaces"/>.</summary>
    public decimal Amount { get; }

    /// <summary>One of the four UN/CEFACT Recommendation 20 codes above, as <c>UnitsOfMeasure</c>'s are.</summary>
    public string Unit { get; }

    private NetContent(decimal amount, string unit)
    {
        Amount = amount;
        Unit = unit;
    }

    public static NetContent Of(decimal amount, string unit)
    {
        // Bug guards: the validator refuses each first (§5.7).
        if (amount is <= 0 or > MaxAmount || decimal.Round(amount, DecimalPlaces) != amount)
            throw new DomainException("A net content must be positive, within its bound and its precision.");
        if (BaseUnitOf(unit) is null)
            throw new DomainException("A net content must be in grams, kilograms, millilitres or litres.");

        return new NetContent(amount, unit);
    }

    /// <summary><see cref="Kilogram"/> for a mass, <see cref="Litre"/> for a volume, and null otherwise.</summary>
    public static string? BaseUnitOf(string? unit) => unit switch
    {
        Gram or Kilogram => Kilogram,
        Millilitre or Litre => Litre,
        _ => null
    };

    /// <summary>The price of one kilogram or litre, and which; null unless a mass or volume is known.</summary>
    /// <remarks>
    /// A product sold by mass or volume prices that unit already, one sold by the piece through what a piece holds;
    /// rounded half to even to the currency's exponent by <see cref="Money.Of"/>, as every price is (ADR-067).
    /// </remarks>
    public static (Money Price, string Per)? PricePerKilogramOrLitre(
        Money price,
        string saleUnit,
        NetContent? netContent)
    {
        if (BaseUnitOf(saleUnit) is { } saleBase)
            return (Money.Of(price.Amount / ToBase(1m, saleUnit), price.Currency), saleBase);
        if (netContent is { Unit: not null } content)
        {
            decimal perBase = price.Amount / ToBase(content.Amount, content.Unit);
            return (Money.Of(perBase, price.Currency), BaseUnitOf(content.Unit)!);
        }

        return null;
    }

    private static decimal ToBase(decimal amount, string unit) =>
        unit is Gram or Millilitre ? amount / 1000m : amount;
}
