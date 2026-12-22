using Ordering.Domain.Orders;

namespace Ordering.Domain.RegularPurchases;

/// <summary>A product one customer buys again and again, and when they are likely to need it next (ADR-353).</summary>
/// <param name="Days">On how many days it was bought.</param>
/// <remarks>Derived whole from their orders and never changed, so it is no aggregate (§5.4).</remarks>
public sealed record RegularPurchase(
    ProductId Product,
    int Days,
    DateTimeOffset FirstBoughtAt,
    DateTimeOffset LastBoughtAt,
    decimal LastQuantity,
    DateTimeOffset RunsOutAt)
{
    /// <summary>The mean time from one purchase to the next.</summary>
    public TimeSpan Interval => (LastBoughtAt - FirstBoughtAt) / (Days - 1);

    /// <summary>The products bought on at least <paramref name="minDays"/> days, each with its estimate.</summary>
    /// <param name="minDays">Two at the least, since one purchase has no interval.</param>
    /// <param name="longest">The most a purchase is taken to last.</param>
    public static IReadOnlyList<RegularPurchase> From(
        IEnumerable<PurchaseDay> purchases,
        int minDays,
        TimeSpan longest)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minDays, 2);

        return
        [
            .. purchases
                .GroupBy(p => p.Product)
                .Where(days => days.Count() >= minDays)
                .Select(days => Estimate([.. days.OrderBy(p => p.BoughtAt)], longest))
        ];
    }

    /// <summary>When it starts to run out: <paramref name="ahead"/> before the estimate, or half the supply where
    /// that is shorter.</summary>
    public DateTimeOffset RunningOutFrom(TimeSpan ahead)
    {
        TimeSpan half = (RunsOutAt - LastBoughtAt) / 2;

        return RunsOutAt - (ahead < half ? ahead : half);
    }

    /// <summary>Running out from <see cref="RunningOutFrom"/> until one more interval has passed with no purchase.
    /// </summary>
    public Supply SupplyAt(DateTimeOffset now, TimeSpan ahead)
    {
        if (now < RunningOutFrom(ahead))
            return Supply.Stocked;

        return now <= RunsOutAt + Interval ? Supply.RunningOut : Supply.Lapsed;
    }

    // What was bought before the last purchase lasted until it, so the last is taken to last in proportion.
    private static RegularPurchase Estimate(PurchaseDay[] days, TimeSpan longest)
    {
        PurchaseDay first = days[0];
        PurchaseDay last = days[^1];
        decimal before = days.SkipLast(1).Sum(p => p.Quantity);
        decimal lasts = (last.BoughtAt - first.BoughtAt).Ticks * (last.Quantity / before);

        return new RegularPurchase(
            last.Product,
            days.Length,
            first.BoughtAt,
            last.BoughtAt,
            last.Quantity,
            last.BoughtAt + TimeSpan.FromTicks((long)Math.Min(lasts, longest.Ticks)));
    }
}
