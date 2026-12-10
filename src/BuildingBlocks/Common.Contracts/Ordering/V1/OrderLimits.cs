namespace Common.Contracts.Ordering.V1;

/// <summary>Enforced by Ordering and the BFF's quote alike; only this assembly crosses (§4.3).</summary>
/// <remarks>No floor: a quantity is a positive multiple of its product's step, the smallest one (ADR-311).</remarks>
public static class OrderLimits
{
    /// <summary>Per product, not per line, and a number whatever the unit: a validator sums first (ADR-045).</summary>
    public const decimal MaxQuantity = 999m;

    /// <summary>Keeps <c>ProjectedPriceReader</c>'s one parameter per product under SQL Server's 2,100.</summary>
    public const int MaxLines = 100;
}
