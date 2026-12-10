namespace Common.Domain;

/// <summary>The decimal places a quantity may have in each unit a product is sold in, held once (ADR-268).</summary>
/// <remarks>The codes are UN/CEFACT Recommendation 20's; ADR-268 says why an unlisted one has no default.</remarks>
public static class UnitsOfMeasure
{
    /// <summary>Recommendation 20's "one", the unit of a product sold by the piece.</summary>
    public const string Piece = "C62";

    /// <summary>The finest precision any listed unit has, and so the scale a quantity's column takes.</summary>
    public const int MaxDecimalPlaces = 3;

    /// <summary>Null for a code the table does not list, which no product may be sold in.</summary>
    public static int? DecimalPlacesOf(string unit) => unit switch
    {
        Piece or "GRM" => 0,
        "KGM" or "LTR" or "MTR" => MaxDecimalPlaces,
        _ => null
    };

    /// <summary>The most a quantity may be packed as: raised by the tolerance and cut to the unit's places
    /// (ADR-315).</summary>
    /// <remarks>Cut, never rounded, so the bound a payment holds is never above what the tolerance allows.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The unit is unlisted, or the tolerance is outside zero to
    /// one.</exception>
    public static decimal UpperBound(decimal quantity, decimal tolerance, string unit)
    {
        if (DecimalPlacesOf(unit) is not { } places)
            throw new ArgumentOutOfRangeException(nameof(unit), unit, "The unit is not one the platform lists.");
        ArgumentOutOfRangeException.ThrowIfNegative(tolerance);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(tolerance, 1m);

        return decimal.Round(quantity * (1m + tolerance), places, MidpointRounding.ToZero);
    }
}
