using Ordering.Domain.Orders;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary>How long an order's prices are held, by the rules an operator writes.</summary>
public class PriceHoldRulesTests
{
    private static readonly PriceHoldRules Rules = PriceHoldRules.Off with
    {
        Enabled = true,
        Rules =
        [
            new PriceHoldRule("KZT", PriceMeasure.UnitPrice, 50_000m, null, TimeSpan.FromMinutes(10)),
            new PriceHoldRule("KZT", PriceMeasure.UnitPrice, null, 1_000m, TimeSpan.FromMinutes(30)),
            new PriceHoldRule("KZT", PriceMeasure.OrderTotal, 100_000m, null, TimeSpan.FromMinutes(10))
        ]
    };

    [Theory]
    [InlineData(new[] { 5_000d }, 5_000d, 15)]
    [InlineData(new[] { 500d }, 500d, 30)]
    [InlineData(new[] { 500d, 5_000d }, 5_500d, 15)]
    [InlineData(new[] { 500d, 50_000d }, 50_500d, 10)]
    [InlineData(new[] { 999.99d }, 999.99d, 30)]
    [InlineData(new[] { 1_000d }, 1_000d, 15)]
    [InlineData(new[] { 49_999.99d }, 49_999.99d, 15)]
    [InlineData(new[] { 500d }, 99_999.99d, 30)]
    public void An_order_takes_the_shortest_window_of_its_lines_and_of_its_total(
        double[] unitPrices,
        double total,
        int minutes) =>
        Rules
            .WindowFor("KZT", unitPrices.Select(p => (decimal)p), (decimal)total)
            .ShouldBe(TimeSpan.FromMinutes(minutes));

    [Fact]
    public void A_large_order_of_cheap_items_is_shortened_by_its_total() =>
        Rules
            .WindowFor("KZT", Enumerable.Repeat(500m, 200), 100_000m)
            .ShouldBe(TimeSpan.FromMinutes(10));

    [Fact]
    public void A_rule_is_about_its_own_currency() =>
        Rules.WindowFor("EUR", [500m], 500m).ShouldBe(TimeSpan.FromMinutes(15));

    [Fact]
    public void A_line_two_rules_match_takes_the_shorter()
    {
        PriceHoldRules overlapping = Rules with
        {
            Rules =
            [
                new PriceHoldRule("KZT", PriceMeasure.UnitPrice, 100m, 1_000m, TimeSpan.FromMinutes(40)),
                new PriceHoldRule("KZT", PriceMeasure.UnitPrice, 400m, null, TimeSpan.FromMinutes(25)),
                new PriceHoldRule("KZT", PriceMeasure.UnitPrice, null, 600m, TimeSpan.FromMinutes(35))
            ]
        };

        overlapping.WindowFor("KZT", [500m], 500m).ShouldBe(TimeSpan.FromMinutes(25));
    }

    [Fact]
    public void A_total_whose_window_is_longer_lengthens_nothing()
    {
        PriceHoldRules longer = Rules with
        {
            Rules = [new PriceHoldRule("KZT", PriceMeasure.OrderTotal, 1m, null, TimeSpan.FromMinutes(45))]
        };

        longer.WindowFor("KZT", [500m], 500m).ShouldBe(TimeSpan.FromMinutes(15));
    }

    [Fact]
    public void Nothing_is_held_unless_an_operator_says_so()
    {
        PriceHoldRules.Off.Enabled.ShouldBeFalse();
        PriceHoldRules.Off.DefaultWindow.ShouldBe(TimeSpan.FromMinutes(15));
        PriceHoldRules.Off.Rules.ShouldBeEmpty();
        PriceHoldRules.Off.ConsentTimeout.ShouldBe(TimeSpan.FromMinutes(10));
        PriceHoldRules.Off.OverallLimit.ShouldBe(TimeSpan.FromMinutes(60));
    }
}
