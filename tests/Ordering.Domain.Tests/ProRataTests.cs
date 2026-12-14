using Common.Domain;
using Ordering.Domain.Common;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary><see cref="ProRata"/>: an amount shared exactly, at any exponent (ADR-067, ADR-339).</summary>
public class ProRataTests
{
    [Fact]
    public void What_rounding_down_leaves_goes_to_the_largest() =>
        Allocated(2m, 8m, 8.99m).ShouldBe([0.94m, 1.06m]);

    [Fact]
    public void Equal_amounts_leave_the_remainder_to_the_first() =>
        Allocated(0.10m, 5m, 5m, 5m).ShouldBe([0.04m, 0.03m, 0.03m]);

    [Fact]
    public void A_remainder_the_largest_has_no_room_for_goes_to_the_next() =>
        Allocated(0.04m, 0.01m, 0.01m, 0.01m, 0.01m, 0.01m).ShouldBe([0.01m, 0.01m, 0.01m, 0.01m, 0m]);

    [Fact]
    public void Nothing_to_take_off_is_shared_as_nothing() => Allocated(0m, 0m, 0m).ShouldBe([0m, 0m]);

    [Fact]
    public void More_than_there_is_to_take_it_off_is_refused() =>
        Should.Throw<DomainException>(() => Allocated(10.01m, 5m, 5m));

    [Theory]
    [InlineData("EUR", 100)]
    [InlineData("JPY", 1)]
    [InlineData("KWD", 1000)]
    public void Shares_sum_to_the_amount_and_none_passes_what_it_is_taken_off(string currency, int unitsInOne)
    {
        // Seeded, so a failure repeats; small amounts are where a remainder finds no room.
        Random random = new(2492);
        for (int round = 0; round < 2_000; round++)
        {
            int ceiling = round % 2 == 0 ? 4 : 1_000_000;
            Money[] off =
            [
                .. Enumerable
                    .Range(0, random.Next(1, 12))
                    .Select(_ => Money.Of((decimal)random.Next(0, ceiling) / unitsInOne, currency))
            ];
            int whole = (int)(off.Sum(m => m.Amount) * unitsInOne);
            Money amount = Money.Of((decimal)random.Next(0, whole + 1) / unitsInOne, currency);

            IReadOnlyList<Money> shares = ProRata.Allocate(amount, off);

            shares.Sum(m => m.Amount).ShouldBe(amount.Amount, $"round {round}");
            shares.Zip(off).ShouldAllBe(pair => pair.First.Amount <= pair.Second.Amount);
        }
    }

    [Theory]
    [InlineData("1.00", "1", "3", "0.33")]
    [InlineData("0.03", "1", "6", "0.00")]
    [InlineData("0.03", "3", "6", "0.02")]
    [InlineData("0.05", "3", "6", "0.02")]
    [InlineData("1.00", "0", "6", "0.00")]
    [InlineData("0.94", "8.80", "8.00", "1.03")]
    public void A_proportion_is_rounded_half_to_even(string amount, string part, string whole, string expected) =>
        ProRata.Of(Eur(D(amount)), Eur(D(part)), Eur(D(whole))).ShouldBe(Eur(D(expected)));

    [Fact]
    public void Amounts_at_the_columns_limit_are_shared_without_overflow()
    {
        const decimal limit = 999_999_999_999_999.99m;

        ProRata.Of(Eur(limit), Eur(limit), Eur(limit)).ShouldBe(Eur(limit));
        Allocated(limit, limit, limit).Sum().ShouldBe(limit);

        // The finest exponent there is, so the most units.
        Money finest = Money.Of(999_999_999_999_999.9999m, "CLF");
        ProRata.Of(finest, finest, finest).ShouldBe(finest);
    }

    private static decimal[] Allocated(decimal amount, params decimal[] off) =>
        [.. ProRata.Allocate(Eur(amount), [.. off.Select(Eur)]).Select(m => m.Amount)];

    private static Money Eur(decimal amount) => Money.Of(amount, "EUR");

    private static decimal D(string value) =>
        decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
