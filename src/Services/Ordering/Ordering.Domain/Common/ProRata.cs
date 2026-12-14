using Common.Domain;

namespace Ordering.Domain.Common;

/// <summary>An amount shared in proportion, in whole minor units and never a fraction of one (ADR-339).</summary>
/// <remarks>Over 128-bit integers: the decimal product of two amounts near the money column's limit would overflow, and
/// a ratio taken first would miss a tie (ADR-067).</remarks>
public static class ProRata
{
    /// <summary><paramref name="amount"/> × <paramref name="part"/> ÷ <paramref name="whole"/>, rounded half to even.
    /// </summary>
    public static Money Of(Money amount, Money part, Money whole)
    {
        Int128 divisor = Units(whole);
        (Int128 quotient, Int128 remainder) = Int128.DivRem(checked(Units(amount) * Units(part)), divisor);
        int half = (remainder * 2).CompareTo(divisor);
        if (half > 0 || (half == 0 && Int128.IsOddInteger(quotient)))
            quotient++;

        return FromUnits(quotient, amount.Currency);
    }

    /// <summary>Shares that sum to <paramref name="amount"/> exactly, none above the amount it is taken off.</summary>
    /// <remarks>Each is rounded down, and what is left goes to the one with the most room, then to the next
    /// (ADR-339).</remarks>
    public static IReadOnlyList<Money> Allocate(Money amount, IReadOnlyList<Money> off)
    {
        Int128[] room = [.. off.Select(Units)];
        Int128 whole = room.Aggregate(Int128.Zero, (sum, units) => sum + units);
        Int128 total = Units(amount);
        if (total > whole)
            throw new DomainException("A discount is at most what it is taken off.");
        if (total == 0)
            return [.. off.Select(_ => Money.Zero(amount.Currency))];

        Int128[] shares = [.. room.Select(units => checked(total * units) / whole)];
        Int128 left = total - shares.Aggregate(Int128.Zero, (sum, units) => sum + units);
        foreach (int index in Enumerable.Range(0, room.Length).OrderByDescending(i => room[i]))
        {
            Int128 taken = Int128.Min(left, room[index] - shares[index]);
            shares[index] += taken;
            left -= taken;
        }

        return [.. shares.Select(units => FromUnits(units, amount.Currency))];
    }

    private static Int128 Units(Money money) => (Int128)(money.Amount * UnitsInOne(money.Currency));

    private static Money FromUnits(Int128 units, string currency) =>
        Money.Of((decimal)units / UnitsInOne(currency), currency);

    private static decimal UnitsInOne(string currency) =>
        Enumerable.Repeat(10m, CurrencyMinorUnits.Of(currency)).Aggregate(1m, (power, ten) => power * ten);
}
