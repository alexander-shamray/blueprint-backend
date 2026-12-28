using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary><see cref="Order.Compare"/>: what an unpaid order would come to at the current prices.</summary>
public class OrderRepricingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);

    private static readonly TaxRate Standard = TaxRate.Of("standard", 0.2m);

    private static readonly ProductId Lamp = ProductId.New();

    private static readonly ProductId Apples = ProductId.New();

    private static Money Eur(decimal amount) => Money.Of(amount, "EUR");

    private static OrderItem ALamp(decimal price, TaxRate? tax = null) =>
        new(Lamp, UnitsOfMeasure.Piece, 1m, Eur(price), 0m, "Lamp", tax);

    // Two kilograms, and a bound of three.
    private static OrderItem SomeApples(decimal price) => new(Apples, "KGM", 2m, Eur(price), 0.5m, "Apples");

    private static Order AnOrder(
        IReadOnlyList<OrderItem> items,
        IReadOnlyList<ChargeItem>? charges = null,
        IReadOnlyList<DiscountItem>? discounts = null,
        bool pricesIncludeTax = true) =>
        Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            items,
            "EUR",
            [],
            Now,
            pricesIncludeTax: pricesIncludeTax,
            charges: charges,
            discounts: discounts);

    private static Dictionary<ProductId, CurrentPrice> Prices(decimal? lamp = null, decimal? apples = null)
    {
        Dictionary<ProductId, CurrentPrice> prices = [];
        if (lamp is { } ofLamp)
            prices[Lamp] = new(ofLamp, UnitsOfMeasure.Piece);
        if (apples is { } ofApples)
            prices[Apples] = new(ofApples, "KGM");
        return prices;
    }

    private static void ShouldBeAsHeld(PriceComparison comparison, Order order)
    {
        comparison.Changed.ShouldBeEmpty();
        comparison.Rises.ShouldBeFalse();
        comparison.Total.ShouldBe(order.Total);
        comparison.AuthorisationAmount.ShouldBe(order.AuthorisationAmount);
    }

    [Fact]
    public void The_same_prices_are_no_change()
    {
        Order order = AnOrder([ALamp(100m, Standard), SomeApples(4m)]);

        ShouldBeAsHeld(order.Compare(Prices(100m, 4m), pricesIncludeTax: true), order);
    }

    [Fact]
    public void A_line_that_rose_is_priced_with_the_charge_and_the_tax_and_the_order_is_left_as_it_was()
    {
        Order order = AnOrder(
            [ALamp(100m, Standard), SomeApples(4m)],
            [new(ChargeKind.Of("delivery"), Eur(5m), Standard)],
            pricesIncludeTax: false);
        order.Total.ShouldBe(Eur(134m), "120.00 of the lamp, 8.00 of apples and 6.00 of delivery");

        PriceComparison comparison = order.Compare(Prices(108m, 4m), pricesIncludeTax: false);

        comparison.Changed.ShouldBe([(order.Lines[0].Id, 100m, 108m)]);
        comparison.Total.ShouldBe(Eur(143.60m));
        comparison.AuthorisationAmount.ShouldBe(Eur(147.60m), "a kilogram of apples more");
        comparison.Rises.ShouldBeTrue();
        order.Total.ShouldBe(Eur(134m));
        order.Lines[0].UnitPrice.ShouldBe(Eur(100m));
    }

    // The lamp at 100.00, and apples at 4.00 of which 2 kg are ordered and 3 kg may be packed: 108.00 and 112.00.
    [Theory]
    [InlineData(90, 5, 100, 105, false)]
    [InlineData(97.5, 5, 107.50, 112.50, true)]
    [InlineData(105, 2, 109, 111, true)]
    [InlineData(104, 5, 114, 119, true)]
    public void It_rises_where_either_amount_does(
        decimal lamp,
        decimal apples,
        decimal total,
        decimal authorisation,
        bool rises)
    {
        Order order = AnOrder([ALamp(100m), SomeApples(4m)]);

        PriceComparison comparison = order.Compare(Prices(lamp, apples), pricesIncludeTax: true);

        comparison.Changed.Count.ShouldBe(2);
        comparison.Total.ShouldBe(Eur(total));
        comparison.AuthorisationAmount.ShouldBe(Eur(authorisation));
        comparison.Rises.ShouldBe(rises);
    }

    [Fact]
    public void A_product_with_no_current_price_keeps_the_one_it_holds()
    {
        Order order = AnOrder([ALamp(100m)]);

        ShouldBeAsHeld(order.Compare(Prices(apples: 9m), pricesIncludeTax: true), order);
    }

    [Fact]
    public void A_price_by_another_unit_is_not_the_lines()
    {
        Order order = AnOrder([ALamp(100m)]);
        Dictionary<ProductId, CurrentPrice> byWeight = new() { [Lamp] = new(300m, "KGM") };

        ShouldBeAsHeld(order.Compare(byWeight, pricesIncludeTax: true), order);
    }

    [Fact]
    public void A_price_under_the_other_tax_rule_is_not_the_orders()
    {
        Order order = AnOrder([ALamp(100m, Standard)]);

        ShouldBeAsHeld(order.Compare(Prices(120m), pricesIncludeTax: false), order);
    }

    // What was granted is 50.00 whatever the lamp costs, and never more than the lamp.
    [Theory]
    [InlineData(30, 0)]
    [InlineData(80, 30)]
    [InlineData(0, 0)]
    public void A_discount_is_at_most_what_the_line_comes_to(decimal lamp, decimal total)
    {
        Order order = AnOrder([ALamp(100m)], discounts: [new("promotion", Eur(50m), Lamp)]);

        PriceComparison comparison = order.Compare(Prices(lamp), pricesIncludeTax: true);

        comparison.Total.ShouldBe(Eur(total));
        comparison.AuthorisationAmount.ShouldBe(Eur(total));
        comparison.Rises.ShouldBeFalse();
    }
}
