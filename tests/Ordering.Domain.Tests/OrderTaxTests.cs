using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary>An order's tax: kept per line at the rate of its day, and in the total or on top of it (ADR-337).</summary>
public class OrderTaxTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    private static readonly TaxRate Standard = TaxRate.Of("standard", 0.2m);

    private static readonly TaxRate Reduced = TaxRate.Of("reduced", 0.05m);

    // Apples by the kilogram at 4.00, bound 2.2 kg, reduced; a lamp at 9.99, standard.
    private static Order AnOrder(bool pricesIncludeTax) =>
        Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [
                new(ProductId.New(), "KGM", 2m, Money.Of(4m, "EUR"), 0.1m, "Apples", Reduced),
                new(ProductId.New(), UnitsOfMeasure.Piece, 1m, Money.Of(9.99m, "EUR"), 0m, "Lamp", Standard)
            ],
            "EUR",
            [],
            Now,
            SubstitutionPolicy.Allow,
            pricesIncludeTax);

    private static Order AConfirmedOrder(bool pricesIncludeTax)
    {
        Order order = AnOrder(pricesIncludeTax);
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        order.ClearDomainEvents();
        return order;
    }

    [Fact]
    public void Prices_that_include_tax_leave_the_total_the_sum_of_the_lines()
    {
        Order order = AnOrder(pricesIncludeTax: true);

        order.Lines.Select(l => l.TaxAmount.Amount).ShouldBe([0.38m, 1.66m]);
        order.Subtotal.ShouldBe(Money.Of(17.99m, "EUR"));
        order.TaxTotal.ShouldBe(Money.Of(2.04m, "EUR"));
        order.Total.ShouldBe(Money.Of(17.99m, "EUR"));
        order.AuthorisationAmount.ShouldBe(Money.Of(18.79m, "EUR"));
    }

    [Fact]
    public void Prices_that_exclude_tax_have_it_added_to_the_total_and_to_the_amount_authorised()
    {
        Order order = AnOrder(pricesIncludeTax: false);

        order.Lines.Select(l => l.TaxAmount.Amount).ShouldBe([0.40m, 2.00m]);
        order.Subtotal.ShouldBe(Money.Of(17.99m, "EUR"));
        order.TaxTotal.ShouldBe(Money.Of(2.40m, "EUR"));
        order.Total.ShouldBe(Money.Of(20.39m, "EUR"));
        order.AuthorisationAmount.ShouldBe(Money.Of(21.23m, "EUR"), "2.2 kg is 8.80, and 0.44 of tax on it");
    }

    [Fact]
    public void An_order_with_no_rates_bears_no_tax_and_costs_the_sum_of_its_lines()
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), UnitsOfMeasure.Piece, 2m, Money.Of(5m, "EUR"), 0m)],
            "EUR",
            [],
            Now,
            pricesIncludeTax: false);

        order.Lines.Single().Tax.ShouldBe(TaxRate.None);
        order.TaxTotal.ShouldBe(Money.Zero("EUR"));
        order.Total.ShouldBe(Money.Of(10m, "EUR"));
    }

    [Fact]
    public void A_merged_line_is_taxed_once_on_what_it_comes_to()
    {
        ProductId product = ProductId.New();
        OrderItem item = new(product, UnitsOfMeasure.Piece, 1m, Money.Of(0.12m, "EUR"), 0m, Tax: Standard);

        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [item, item],
            "EUR",
            [],
            Now,
            pricesIncludeTax: false);

        order.Lines.Single().TaxAmount.ShouldBe(Money.Of(0.05m, "EUR"), "two taxed apart would be 0.04");
    }

    [Fact]
    public void A_product_given_twice_at_two_rates_is_refused()
    {
        OrderItem item = new(ProductId.New(), UnitsOfMeasure.Piece, 1m, Money.Of(1m, "EUR"), 0m, Tax: Standard);

        Should.Throw<DomainException>(() => Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [item, item with { Tax = Reduced }],
            "EUR",
            [],
            Now));
    }

    [Fact]
    public void Every_event_that_carries_the_lines_carries_their_names_their_tax_and_how_the_total_is_made_up()
    {
        Order order = AnOrder(pricesIncludeTax: false);
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 1m)], Now);
        order.MarkPacked(Now);

        Money none = Money.Zero("EUR");
        OrderBreakdown placed = new(Money.Of(17.99m, "EUR"), Money.Of(2.40m, "EUR"), false, none, none);
        OrderBreakdown amended = new(Money.Of(13.99m, "EUR"), Money.Of(2.20m, "EUR"), false, none, none);
        Raised<OrderPlacedDomainEvent>(order).Breakdown.ShouldBe(placed);
        Raised<OrderConfirmedDomainEvent>(order).Breakdown.ShouldBe(placed);
        Raised<OrderAmendedDomainEvent>(order).Breakdown.ShouldBe(amended);
        Raised<OrderPackedDomainEvent>(order).Breakdown.ShouldBe(amended);
        Raised<OrderPackedDomainEvent>(order).Total.ShouldBe(Money.Of(16.19m, "EUR"));

        OrderLineSnapshot apples = Raised<OrderPackedDomainEvent>(order).Lines[0];
        apples.ProductName.ShouldBe("Apples");
        apples.Tax.ShouldBe(new LineTax("reduced", 0.05m, Money.Of(0.20m, "EUR")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_bound_amended_to_whole_is_never_more_than_was_held(bool pricesIncludeTax)
    {
        Order order = AConfirmedOrder(pricesIncludeTax);

        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 2.2m)], Now);

        order.Total.ShouldBe(order.HeldAmount!.Value);
    }

    [Fact]
    public void A_product_put_on_the_order_is_held_to_the_amount_with_its_tax_on_top()
    {
        Order order = AConfirmedOrder(pricesIncludeTax: false);
        OrderAddition Added(decimal price) =>
            new(ProductId.New(), UnitsOfMeasure.Piece, 1m, Money.Of(price, "EUR"), null, "Candle", Standard);

        // 21.23 is held and 20.39 ordered: 0.84 is left, which is 0.70 and its 0.14 of tax.
        Should.Throw<DomainException>(() => order.Amend(Guid.CreateVersion7(), [], Now, [Added(0.71m)]))
            .Message.ShouldContain("amount held");

        order.Amend(Guid.CreateVersion7(), [], Now, [Added(0.70m)]);

        OrderLine candle = order.Lines[^1];
        candle.ProductName.ShouldBe("Candle");
        candle.Tax.ShouldBe(Standard);
        candle.TaxAmount.ShouldBe(Money.Of(0.14m, "EUR"));
        order.Total.ShouldBe(Money.Of(21.23m, "EUR"));
    }

    [Fact]
    public void A_proposal_keeps_the_rate_it_was_made_at_and_an_acceptance_applies_it()
    {
        Order order = AConfirmedOrder(pricesIncludeTax: false);
        OrderLine apples = order.Lines[0];
        OrderLine lamp = order.Lines[1];
        OrderAddition candle = new(
            ProductId.New(),
            UnitsOfMeasure.Piece,
            2m,
            Money.Of(3m, "EUR"),
            lamp.Id,
            "Candle",
            Standard);

        order.Propose(Guid.CreateVersion7(), [(apples.Id, 2.5m)], Now, TimeSpan.FromMinutes(5), [candle]);

        OrderAmendmentProposedDomainEvent proposed = Raised<OrderAmendmentProposedDomainEvent>(order);
        proposed.Breakdown.ShouldBe(new OrderBreakdown(
            Money.Of(16m, "EUR"),
            Money.Of(1.70m, "EUR"),
            false,
            Money.Zero("EUR"),
            Money.Zero("EUR")));
        proposed.Total.ShouldBe(Money.Of(17.70m, "EUR"));
        proposed.Lines.Select(l => (l.ProductName, l.Tax!.Amount.Amount))
            .ShouldBe([("Apples", 0.50m), ("Lamp", 0m), ("Candle", 1.20m)]);

        order.AcceptProposal(order.OpenProposal!.Id, Now, TimeSpan.FromMinutes(5));

        order.Total.ShouldBe(proposed.Total, "the customer pays what they were shown");
        order.Lines[^1].Tax.ShouldBe(Standard);
        order.Lines[^1].ProductName.ShouldBe("Candle");
    }

    private static TEvent Raised<TEvent>(Order order) => order.DomainEvents.OfType<TEvent>().ShouldHaveSingleItem();
}
