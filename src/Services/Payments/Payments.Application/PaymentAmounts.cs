using Common.Domain;

namespace Payments.Application;

/// <summary>Ordering's decimal(19,4) (§7.2), so any total it stores fits, and the provider's minor units.</summary>
public static class PaymentAmounts
{
    public const int Precision = 19;
    public const int Scale = 4;

    /// <summary>The first amount a decimal(19,4) column cannot hold.</summary>
    public const decimal Ceiling = 1_000_000_000_000_000m;

    /// <summary>The amount at its currency's exponent, the scale it travels at (ADR-067).</summary>
    /// <remarks>A decimal(19,4) column returns four places; Notifications renders the scale it gets
    /// (ADR-053).</remarks>
    public static decimal AtExponent(decimal amount, string currency) =>
        decimal.Round(amount, CurrencyMinorUnits.Of(currency), MidpointRounding.ToEven);

    /// <summary>The amount in its currency's minor units (ADR-067), or null where no whole <c>long</c> is it.</summary>
    /// <remarks>A negative amount is none: no operation of §3.1's port moves less than nothing.</remarks>
    public static long? ToMinorUnits(decimal amount, string currency)
    {
        int exponent = CurrencyMinorUnits.Of(currency);
        decimal minor = amount;

        for (int place = 0; place < exponent; place++)
            minor *= 10m;

        return minor >= 0m && minor == decimal.Truncate(minor) && minor <= long.MaxValue
            ? decimal.ToInt64(minor)
            : null;
    }

    /// <summary>Whether an amount fits the column every amount here is stored in.</summary>
    public static bool Fits(decimal amount) => decimal.Abs(amount) < 1_000_000_000_000_000m;

    /// <summary>The amount a provider gave in minor units, at its currency's exponent (ADR-067).</summary>
    public static decimal FromMinorUnits(long minor, string currency)
    {
        decimal amount = minor;

        for (int place = CurrencyMinorUnits.Of(currency); place > 0; place--)
            amount /= 10m;

        return amount;
    }
}
