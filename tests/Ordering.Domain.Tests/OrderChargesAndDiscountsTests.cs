using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary>What an order costs beside its lines, and what is taken off either (ADR-339).</summary>
public class OrderChargesAndDiscountsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    private static readonly TaxRate Standard = TaxRate.Of("standard", 0.2m);

    private static readonly TaxRate Reduced = TaxRate.Of("reduced", 0.05m);

    private static readonly ChargeKind Delivery = ChargeKind.Of("delivery");

    private static readonly ProductId Apples = ProductId.New();

    private static readonly ProductId Lamp = ProductId.New();

    private static readonly ChargeItem[] OneDelivery = [new(Delivery, Eur(3m), Standard)];

    // 1.00 off the lamp, 1.50 off the delivery, and 2.00 off the order: 0.94 of it the apples', 1.06 the lamp's.
    private static readonly DiscountItem[] ThreeDiscounts =
    [
        new("loyalty", Eur(2m)),
        new("promotion", Eur(1m), Lamp),
        new("promotion", Eur(1.5m), Charge: Delivery)
    ];

    private static Money Eur(decimal amount) => Money.Of(amount, "EUR");

    // Apples by the kilogram at 4.00, bound 2.2 kg, reduced; a lamp at 9.99, standard.
    private static Order AnOrder(
        IReadOnlyList<ChargeItem>? charges,
        IReadOnlyList<DiscountItem>? discounts,
        bool pricesIncludeTax = false) =>
        Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [
                new(Apples, "KGM", 2m, Eur(4m), 0.1m, "Apples", Reduced),
                new(Lamp, UnitsOfMeasure.Piece, 1m, Eur(9.99m), 0m, "Lamp", Standard)
            ],
            "EUR",
            [],
            Now,
            SubstitutionPolicy.Allow,
            pricesIncludeTax,
            charges,
            discounts);

    private static Order AConfirmedOrder(bool pricesIncludeTax = false)
    {
        Order order = AnOrder(OneDelivery, ThreeDiscounts, pricesIncludeTax);
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        order.ClearDomainEvents();
        return order;
    }

    [Theory]
    [InlineData(false, 2.24, 18.73, 19.48)]
    [InlineData(true, 1.91, 16.49, 17.20)]
    public void The_total_is_the_lines_and_the_charges_less_the_discounts_and_the_tax_on_what_is_left(
        bool pricesIncludeTax,
        double tax,
        double total,
        double authorised)
    {
        Order order = AnOrder(OneDelivery, ThreeDiscounts, pricesIncludeTax);

        order.Lines.Select(l => l.DiscountAmount.Amount).ShouldBe([0.94m, 2.06m]);
        order.Subtotal.ShouldBe(Eur(17.99m));
        order.ChargesTotal.ShouldBe(Eur(3m));
        order.DiscountTotal.ShouldBe(Eur(4.50m));
        order.TaxTotal.ShouldBe(Eur((decimal)tax));
        order.Total.ShouldBe(Eur((decimal)total));
        order.AuthorisationAmount.ShouldBe(Eur((decimal)authorised), "the apples at 2.2 kg, with 1.03 off them");
    }

    [Fact]
    public void Each_line_and_charge_says_what_was_taken_off_it()
    {
        Order order = AnOrder(OneDelivery, ThreeDiscounts);

        order.Lines[0].Discounts.ShouldBe([new GrantedDiscount("loyalty", 0.94m)]);
        order.Lines[1].Discounts.ShouldBe(
            [new GrantedDiscount("promotion", 1m), new GrantedDiscount("loyalty", 1.06m)]);
        OrderCharge delivery = order.Charges.ShouldHaveSingleItem();
        delivery.Id.ShouldBe(Delivery);
        delivery.Discounts.ShouldBe([new GrantedDiscount("promotion", 1.5m)]);
        delivery.DiscountAmount.ShouldBe(Eur(1.5m));
        delivery.TaxAmount.ShouldBe(Eur(0.30m));
    }

    [Fact]
    public void What_the_shares_leave_goes_to_the_line_with_the_most_left_and_not_the_dearest()
    {
        // The lamp keeps 0.99 of its 9.99, so 1.00 is shared over 8.00 and 0.99: 0.88 and 0.11 leave 0.01.
        Order order = AnOrder(null, [new("promotion", Eur(9m), Lamp), new("loyalty", Eur(1m))]);

        order.Lines.Select(l => l.DiscountAmount).ShouldBe([Eur(0.89m), Eur(9.11m)]);
    }

    [Fact]
    public void An_order_may_be_given_away_whole()
    {
        Order order = AnOrder([], [new("promotion", Eur(17.99m))]);

        order.Total.ShouldBe(Eur(0m));
        order.TaxTotal.ShouldBe(Eur(0m));
        order.AuthorisationAmount.ShouldBe(Eur(0m));
    }

    public static TheoryData<string, ChargeItem[], DiscountItem[]> Refused => new()
    {
        { "two charges of a kind", [.. OneDelivery, .. OneDelivery], [] },
        { "a charge in another currency", [new(Delivery, Money.Of(3m, "USD"))], [] },
        { "a discount in another currency", [], [new("promotion", Money.Of(1m, "USD"))] },
        { "a discount of nothing", [], [new("promotion", Eur(0m))] },
        { "a code in capitals", [], [new("PROMOTION", Eur(1m))] },
        { "a product the order lacks", [], [new("promotion", Eur(1m), ProductId.New())] },
        { "a charge the order lacks", [], [new("promotion", Eur(1m), Charge: Delivery)] },
        { "both a line and a charge", OneDelivery, [new("promotion", Eur(1m), Lamp, Delivery)] },
        { "more than the line costs", [], [new("promotion", Eur(10m), Lamp)] },
        { "more than is left of the line", [], [new("a", Eur(9m), Lamp), new("b", Eur(1m), Lamp)] },
        { "more than the charge costs", OneDelivery, [new("promotion", Eur(3.01m), Charge: Delivery)] },
        { "more than the lines cost, the charge not counted", OneDelivery, [new("promotion", Eur(18m))] }
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void What_no_order_could_bear_is_refused(string what, ChargeItem[] charges, DiscountItem[] discounts) =>
        Should.Throw<DomainException>(() => AnOrder(charges, discounts), what);

    [Theory]
    [InlineData("")]
    [InlineData("Delivery")]
    [InlineData("home delivery")]
    public void A_kind_no_column_or_contract_could_hold_alike_is_refused(string kind) =>
        Should.Throw<DomainException>(() => ChargeKind.Of(kind));

    [Fact]
    public void An_amendment_rescales_the_lines_discount_and_moves_no_charge()
    {
        Order order = AConfirmedOrder();

        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 1m)], Now);

        order.Lines[0].DiscountAmount.ShouldBe(Eur(0.47m));
        order.Lines[0].TaxAmount.ShouldBe(Eur(0.18m), "5% of 3.53");
        order.Lines[1].DiscountAmount.ShouldBe(Eur(2.06m));
        order.ChargesTotal.ShouldBe(Eur(3m));
        order.Charges.Single().DiscountAmount.ShouldBe(Eur(1.5m));
    }

    [Fact]
    public void A_line_amended_away_and_back_has_the_discount_it_was_given()
    {
        Order order = AConfirmedOrder();

        foreach (decimal quantity in new[] { 0.333m, 1.777m, 0m, 0.001m, 2m })
            order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, quantity)], Now);

        order.Lines[0].DiscountAmount.ShouldBe(Eur(0.94m));
        order.Total.ShouldBe(Eur(18.73m));
    }

    [Fact]
    public void A_product_put_on_the_order_has_no_discount()
    {
        Order order = AConfirmedOrder();

        order.Amend(
            Guid.CreateVersion7(),
            [],
            Now,
            [new OrderAddition(ProductId.New(), UnitsOfMeasure.Piece, 1m, Eur(2m), order.Lines[1].Id, "Candle")]);

        order.Lines[1].DiscountAmount.ShouldBe(Eur(0m));
        order.Lines[^1].DiscountAmount.ShouldBe(Eur(0m));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void No_amendment_within_the_bound_passes_what_was_held_and_every_total_is_the_sum_of_its_parts(
        bool pricesIncludeTax)
    {
        Order order = AConfirmedOrder(pricesIncludeTax);
        Random random = new(2492);

        for (int round = 0; round < 500; round++)
        {
            order.ClearDomainEvents();
            order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, random.Next(0, 2201) / 1000m)], Now);

            order.Total.Amount.ShouldBeLessThanOrEqualTo(order.HeldAmount!.Value.Amount);
            if (order.DomainEvents.OfType<OrderAmendedDomainEvent>().SingleOrDefault() is not { } amended)
                continue;

            OrderBreakdown breakdown = amended.Breakdown!;
            decimal net = amended.Lines.Sum(l => (l.UnitPrice * l.Quantity).Amount - l.Discount!.Value.Amount)
                + amended.Charges!.Sum(c => c.Amount.Amount - c.Discount.Amount);
            decimal tax = amended.Lines.Sum(l => l.Tax!.Amount.Amount) + amended.Charges!.Sum(c => c.Tax.Amount.Amount);
            breakdown.Tax.Amount.ShouldBe(tax);
            amended.Total.Amount.ShouldBe(pricesIncludeTax ? net : net + tax);
            amended.Total.ShouldBe(breakdown.Total());
        }

        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 2.2m)], Now);
        order.Total.ShouldBe(order.HeldAmount!.Value, "the bound was what the hold was for");
    }

    [Fact]
    public void A_proposal_shows_each_lines_discount_as_it_would_be_and_an_acceptance_costs_what_it_showed()
    {
        Order order = AConfirmedOrder();

        order.Propose(
            Guid.CreateVersion7(),
            [(order.Lines[0].Id, 2.2m), (order.Lines[1].Id, 0m)],
            Now,
            TimeSpan.FromMinutes(5),
            [new OrderAddition(ProductId.New(), UnitsOfMeasure.Piece, 1m, Eur(2m), null, "Candle", Standard)]);

        OrderAmendmentProposedDomainEvent proposed =
            order.DomainEvents.OfType<OrderAmendmentProposedDomainEvent>().ShouldHaveSingleItem();
        proposed.Lines.Select(l => l.Discount!.Value.Amount).ShouldBe([1.03m, 0m, 0m]);
        proposed.Lines.Select(l => l.Tax!.Amount.Amount).ShouldBe([0.39m, 0m, 0.40m]);
        proposed.Charges!.ShouldHaveSingleItem().Discount.ShouldBe(Eur(1.5m));
        proposed.Breakdown!.Discounts.ShouldBe(Eur(2.53m));
        proposed.Total.ShouldBe(Eur(12.36m), "8.16 of apples, 2.40 of candle and 1.80 of delivery");

        order.AcceptProposal(order.OpenProposal!.Id, Now, TimeSpan.FromMinutes(5));

        order.Total.ShouldBe(proposed.Total);
    }

    [Fact]
    public void Every_event_that_carries_the_lines_carries_the_charges_and_what_was_taken_off()
    {
        Order order = AnOrder(OneDelivery, ThreeDiscounts);
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        order.MarkPacked(Now);

        OrderBreakdown breakdown = new(Eur(17.99m), Eur(2.24m), false, Eur(4.50m), Eur(3m));
        OrderChargeSnapshot charge =
            new("delivery", Eur(3m), Eur(1.5m), new LineTax("standard", 0.2m, Eur(0.30m)));
        OrderPlacedDomainEvent placed = order.DomainEvents.OfType<OrderPlacedDomainEvent>().ShouldHaveSingleItem();
        placed.Breakdown.ShouldBe(breakdown);
        placed.Charges.ShouldBe([charge]);
        placed.Lines[1].Discount.ShouldBe(Eur(2.06m));
        OrderConfirmedDomainEvent confirmed =
            order.DomainEvents.OfType<OrderConfirmedDomainEvent>().ShouldHaveSingleItem();
        confirmed.Breakdown.ShouldBe(breakdown);
        confirmed.Charges.ShouldBe([charge]);
        OrderPackedDomainEvent packed = order.DomainEvents.OfType<OrderPackedDomainEvent>().ShouldHaveSingleItem();
        packed.Breakdown.ShouldBe(breakdown);
        packed.Charges.ShouldBe([charge]);
    }
}
