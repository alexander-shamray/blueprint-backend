using Ordering.Domain.RegularPurchases;

namespace Ordering.Application.RegularPurchases.GetRegularPurchases;

/// <param name="Recorded">False once the customer switched it off; <paramref name="Products"/> is then empty.</param>
/// <param name="Products">The soonest to run out first.</param>
public sealed record RegularPurchasesView(bool Recorded, IReadOnlyList<RegularPurchaseView> Products);

/// <param name="ProductName">Null where no event that names it has reached Ordering.</param>
/// <param name="PurchaseDays">On how many days it was bought.</param>
/// <param name="IntervalDays">The mean number of days from one to the next.</param>
/// <param name="RunsOutAt">An estimate, from how long earlier purchases lasted.</param>
/// <param name="Supply">A <see cref="SupplyCodes"/> code.</param>
public sealed record RegularPurchaseView(
    Guid ProductId,
    string? ProductName,
    string Unit,
    int PurchaseDays,
    decimal IntervalDays,
    DateTimeOffset LastBoughtAt,
    decimal LastQuantity,
    DateTimeOffset RunsOutAt,
    string Supply);

/// <summary>A <see cref="Supply"/> on the wire, so renaming a member moves no client.</summary>
public static class SupplyCodes
{
    public const string Stocked = "stocked";

    public const string RunningOut = "running_out";

    public const string Lapsed = "lapsed";

    internal static string Of(Supply supply) =>
        supply switch
        {
            Supply.Stocked => Stocked,
            Supply.RunningOut => RunningOut,
            Supply.Lapsed => Lapsed,
            _ => throw new ArgumentOutOfRangeException(nameof(supply), supply, "No code for this supply.")
        };
}
