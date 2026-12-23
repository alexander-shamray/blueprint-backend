using System.Globalization;
using Common.Domain;
using Microsoft.Extensions.Configuration;

namespace Catalog.Infrastructure.Persistence;

/// <summary>The currency §14.3's seeded products are priced in, and the factor on their amounts.</summary>
/// <remarks>
/// <c>Seed:Currency</c> and <c>Seed:PriceFactor</c>, each at its default when unset or empty. Here rather than in the
/// migrator, which §4.2 keeps from the minor units a price is rounded to (ADR-067).
/// </remarks>
public sealed class SeedPricing
{
    private const string DefaultCurrency = "EUR";

    private readonly decimal _factor;

    private SeedPricing(string currency, decimal factor)
    {
        Currency = currency;
        _factor = factor;
    }

    public string Currency { get; }

    /// <exception cref="InvalidOperationException">A setting no price can be written with.</exception>
    public static SeedPricing From(IConfiguration configuration)
    {
        string currency = configuration["Seed:Currency"] is { Length: > 0 } code ? code : DefaultCurrency;

        if (currency.Length != 3 || !currency.All(char.IsAsciiLetter))
            throw new InvalidOperationException($"Seed:Currency '{currency}' is not a 3-letter currency code.");

        decimal factor = 1m;

        // A point and digits only, so "1,5" is refused rather than read as 15.
        if (configuration["Seed:PriceFactor"] is { Length: > 0 } text
            && (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out factor)
                || factor <= 0))
        {
            throw new InvalidOperationException($"Seed:PriceFactor '{text}' is not a number above zero.");
        }

        return new SeedPricing(currency.ToUpperInvariant(), factor);
    }

    /// <summary>A listed amount at the factor, rounded as the currency's prices are.</summary>
    public decimal Price(decimal listed) =>
        decimal.Round(listed * _factor, CurrencyMinorUnits.Of(Currency), MidpointRounding.ToEven);
}
