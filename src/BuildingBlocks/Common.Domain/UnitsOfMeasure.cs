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
}
