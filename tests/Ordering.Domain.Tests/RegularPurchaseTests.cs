using Ordering.Domain.Orders;
using Ordering.Domain.RegularPurchases;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary>What makes a purchase a regular one, and what its estimate says of the customer's supply (ADR-353).
/// </summary>
public class RegularPurchaseTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Year = TimeSpan.FromDays(365);

    private static readonly TimeSpan Ahead = TimeSpan.FromDays(3);

    private readonly ProductId _milk = ProductId.New();

    [Fact]
    public void The_same_quantity_each_time_lasts_one_more_interval()
    {
        RegularPurchase milk = Of((0, 2m), (10, 2m), (20, 2m));

        milk.Days.ShouldBe(3);
        milk.Interval.ShouldBe(TimeSpan.FromDays(10));
        milk.FirstBoughtAt.ShouldBe(Start);
        milk.LastBoughtAt.ShouldBe(Start.AddDays(20));
        milk.LastQuantity.ShouldBe(2m);
        milk.RunsOutAt.ShouldBe(Start.AddDays(30));
    }

    [Fact]
    public void A_larger_last_purchase_lasts_longer_in_proportion()
    {
        Of((0, 1m), (10, 1m), (20, 3m)).RunsOutAt.ShouldBe(Start.AddDays(50));
    }

    [Fact]
    public void A_purchase_is_taken_to_last_no_longer_than_the_bound()
    {
        Of((0, 0.001m), (10, 0.001m), (20, 99900m)).RunsOutAt.ShouldBe(Start.AddDays(20) + Year);
    }

    [Fact]
    public void Too_few_days_make_no_regular_purchase_whatever_the_quantity()
    {
        RegularPurchase.From(Purchases((0, 50m), (10, 50m)), 3, Year).ShouldBeEmpty();
    }

    [Fact]
    public void Each_product_has_its_own_estimate_whatever_order_the_days_come_in()
    {
        ProductId loaf = ProductId.New();

        IReadOnlyList<RegularPurchase> regular = RegularPurchase.From(
            [
                .. Purchases((4, 1m), (0, 1m), (2, 1m)).Select(p => p with { Product = loaf }),
                .. Purchases((0, 1m), (20, 1m), (10, 1m))
            ],
            3,
            Year);

        regular.Single(p => p.Product == loaf).RunsOutAt.ShouldBe(Start.AddDays(6));
        regular.Single(p => p.Product == _milk).RunsOutAt.ShouldBe(Start.AddDays(30));
    }

    [Theory]
    [InlineData(20, Supply.Stocked)]
    [InlineData(26.9, Supply.Stocked)]
    [InlineData(27, Supply.RunningOut)]
    [InlineData(40, Supply.RunningOut)]
    [InlineData(40.1, Supply.Lapsed)]
    public void It_is_running_out_from_shortly_before_the_estimate_until_an_interval_after(double day, Supply supply)
    {
        Of((0, 2m), (10, 2m), (20, 2m)).SupplyAt(Start.AddDays(day), Ahead).ShouldBe(supply);
    }

    [Fact]
    public void What_lasts_a_day_is_not_running_out_the_moment_it_is_bought()
    {
        RegularPurchase daily = Of((0, 1m), (1, 1m), (2, 1m));

        daily.SupplyAt(Start.AddDays(2.4), Ahead).ShouldBe(Supply.Stocked);
        daily.SupplyAt(Start.AddDays(2.5), Ahead).ShouldBe(Supply.RunningOut);
    }

    private RegularPurchase Of(params (double Day, decimal Quantity)[] purchases) =>
        RegularPurchase.From(Purchases(purchases), 3, Year).ShouldHaveSingleItem();

    private PurchaseDay[] Purchases(params (double Day, decimal Quantity)[] purchases) =>
        [.. purchases.Select(p => new PurchaseDay(_milk, Start.AddDays(p.Day), p.Quantity))];
}
