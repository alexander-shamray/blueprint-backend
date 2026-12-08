namespace Common.Domain;

/// <summary>What a line costs, computed here for every host that multiplies a price by a quantity (ADR-268).</summary>
public static class LineAmount
{
    /// <summary>The product, rounded half to even at the currency's exponent (ADR-067).</summary>
    public static decimal Of(decimal unitPrice, decimal quantity, string currency) =>
        decimal.Round(unitPrice * quantity, CurrencyMinorUnits.Of(currency), MidpointRounding.ToEven);
}
