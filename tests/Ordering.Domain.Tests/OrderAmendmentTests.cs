using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary><see cref="Order.Amend"/>: a confirmed order moved to what was packed (ADR-319), a product the customer did
/// not order among it (ADR-334).</summary>
public class OrderAmendmentTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    // Apples by the kilogram at 4.00 with a tenth's tolerance, bound 2.2 kg; bread by the piece at 2.50, bound 3.
    private static Order AConfirmedOrder(
        decimal? held = null,
        SubstitutionPolicy substitution = SubstitutionPolicy.Allow)
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [
                new(ProductId.New(), "KGM", 2m, Money.Of(4m, "EUR"), 0.1m),
                new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0.1m)
            ],
            "EUR",
            [],
            Now,
            substitution);
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now, held);
        order.ClearDomainEvents();
        return order;
    }

    // Wheat bread by the piece at 2.40, unless a case is about one of its members.
    private static OrderAddition Wheat(
        OrderLine? replaces = null,
        decimal quantity = 3m,
        ProductId? product = null,
        Money? price = null) =>
        new(
            product ?? ProductId.New(),
            UnitsOfMeasure.Piece,
            quantity,
            price ?? Money.Of(2.40m, "EUR"),
            replaces?.Id);

    private static OrderLine Apples(Order order) => order.Lines[0];

    private static OrderLine Bread(Order order) => order.Lines[1];

    [Fact]
    public void A_line_moves_to_what_was_packed_and_the_order_raises_every_line_at_the_next_revision()
    {
        Order order = AConfirmedOrder();

        order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 2.15m), (Bread(order).Id, 0m)], Now.AddHours(1));

        Apples(order).Quantity.ShouldBe(2.15m);
        Apples(order).OrderedQuantity.ShouldBe(2m, "the amendment never moves what was asked for");
        Bread(order).Quantity.ShouldBe(0m, "zero takes the line out of the total and leaves it on the order");
        order.Lines.Count.ShouldBe(2);
        order.Total.ShouldBe(Money.Of(8.60m, "EUR"));
        order.Revision.ShouldBe(1);
        order.Status.ShouldBe(OrderStatus.Confirmed);

        OrderAmendedDomainEvent amended = order.DomainEvents.OfType<OrderAmendedDomainEvent>().ShouldHaveSingleItem();
        amended.Revision.ShouldBe(1);
        amended.Total.ShouldBe(Money.Of(8.60m, "EUR"));
        amended.OccurredAt.ShouldBe(Now.AddHours(1));
        amended.Lines.Select(l => (l.OrderedQuantity, l.Quantity)).ShouldBe([(2m, 2.15m), (3m, 0m)]);
    }

    [Fact]
    public void A_line_the_amendment_does_not_name_keeps_its_quantity()
    {
        Order order = AConfirmedOrder();

        order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 1.9m)], Now);

        Bread(order).Quantity.ShouldBe(3m);
        Bread(order).OrderedQuantity.ShouldBe(3m);
    }

    [Fact]
    public void Each_amendment_that_changes_a_quantity_is_one_revision_above_the_last_and_packing_carries_the_last()
    {
        Order order = AConfirmedOrder();

        order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 1.9m)], Now);
        order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 2.1m)], Now);
        order.MarkPacked(Now);

        order.DomainEvents.OfType<OrderAmendedDomainEvent>().Select(e => e.Revision).ShouldBe([1, 2]);
        OrderPackedDomainEvent packed = order.DomainEvents.OfType<OrderPackedDomainEvent>().ShouldHaveSingleItem();
        packed.Revision.ShouldBe(2);
        packed.Lines[0].OrderedQuantity.ShouldBe(2m);
        packed.Lines[0].Quantity.ShouldBe(2.1m);
    }

    [Fact]
    public void An_amendment_that_changes_nothing_succeeds_and_raises_nothing()
    {
        Order order = AConfirmedOrder();

        order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 2m)], Now);
        order.Amend(Guid.CreateVersion7(), [], Now);

        order.Revision.ShouldBe(0);
        order.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_repeated_amendment_changes_nothing_even_behind_a_later_one_or_the_packing()
    {
        Order order = AConfirmedOrder();
        Guid first = Guid.CreateVersion7();

        order.Amend(first, [(Apples(order).Id, 1.9m)], Now);
        order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 2.1m)], Now);
        order.Amend(first, [(Apples(order).Id, 1.9m)], Now);
        order.MarkPacked(Now);
        order.Amend(first, [(Apples(order).Id, 1.9m)], Now);

        Apples(order).Quantity.ShouldBe(2.1m, "a stale repeat would undo the later amendment");
        order.Revision.ShouldBe(2);
        order.Amendments.Count.ShouldBe(2);
    }

    [Fact]
    public void An_amendment_that_changes_nothing_is_kept_so_its_repeat_cannot_undo_a_later_one()
    {
        Order order = AConfirmedOrder();
        Guid unchanged = Guid.CreateVersion7();

        order.Amend(unchanged, [(Apples(order).Id, 2m)], Now);
        order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 2.1m)], Now);
        order.Amend(unchanged, [(Apples(order).Id, 2m)], Now);

        Apples(order).Quantity.ShouldBe(2.1m);
    }

    [Theory]
    [InlineData(OrderStatus.AwaitingStock)]
    [InlineData(OrderStatus.AwaitingPayment)]
    [InlineData(OrderStatus.Packed)]
    [InlineData(OrderStatus.Shipped)]
    [InlineData(OrderStatus.Cancelled)]
    public void Only_a_confirmed_order_is_amended(OrderStatus status)
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), "KGM", 2m, Money.Of(4m, "EUR"), 0.1m)],
            "EUR",
            [],
            Now);
        if (status is not OrderStatus.AwaitingStock)
            order.ConfirmStock(Now);
        if (status is OrderStatus.Packed or OrderStatus.Shipped or OrderStatus.Cancelled)
            order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        if (status is OrderStatus.Packed or OrderStatus.Shipped)
            order.MarkPacked(Now);
        if (status is OrderStatus.Shipped)
            order.MarkShipped(TrackingNumber.Of("TRK-1"), Now);
        if (status is OrderStatus.Cancelled)
            order.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, Now);
        order.Status.ShouldBe(status);

        Should.Throw<DomainException>(() => order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 1.9m)], Now));
        order.Lines[0].Quantity.ShouldBe(2m);
    }

    [Fact]
    public void A_quantity_up_to_the_lines_upper_bound_is_applied_and_one_above_it_is_refused()
    {
        Order order = AConfirmedOrder();

        order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 2.2m)], Now);
        Should.Throw<DomainException>(() => order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 2.201m)], Now));

        Apples(order).Quantity.ShouldBe(2.2m);
    }

    [Fact]
    public void A_quantity_raised_within_its_bound_is_refused_when_the_total_would_pass_the_amount_held()
    {
        // A channel that does not hold took the total, 15.50, so the margin the bound allows is not there.
        Order order = AConfirmedOrder(held: 15.50m);

        Should.Throw<DomainException>(() => order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 2.1m)], Now));

        order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 1.9m), (Bread(order).Id, 3m)], Now);
        order.Total.ShouldBe(Money.Of(15.10m, "EUR"));
    }

    [Fact]
    public void An_amendment_is_refused_whole_so_a_refused_line_moves_no_other()
    {
        Order order = AConfirmedOrder();

        Should.Throw<DomainException>(() =>
            order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 1.9m), (Bread(order).Id, 4m)], Now));

        Apples(order).Quantity.ShouldBe(2m);
        order.Amendments.ShouldBeEmpty();
        order.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void An_amendment_naming_an_unknown_line_or_one_line_twice_is_refused()
    {
        Order order = AConfirmedOrder();

        Should.Throw<DomainException>(() => order.Amend(Guid.CreateVersion7(), [(OrderLineId.New(), 1m)], Now));
        Should.Throw<DomainException>(() =>
            order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 1.9m), (Apples(order).Id, 1.8m)], Now));
    }

    [Fact]
    public void A_negative_quantity_or_one_finer_than_its_unit_is_refused()
    {
        Order order = AConfirmedOrder();

        Should.Throw<DomainException>(() => order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, -1m)], Now));
        Should.Throw<DomainException>(() => order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 1.9995m)], Now));
        Should.Throw<DomainException>(() => order.Amend(Guid.CreateVersion7(), [(Bread(order).Id, 2.5m)], Now));
    }

    [Fact]
    public void A_replacement_zeroes_the_line_it_names_and_goes_on_one_of_its_own_that_names_it()
    {
        Order order = AConfirmedOrder();
        OrderAddition wheat = Wheat(replaces: Bread(order));

        order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 1.9m)], Now, [wheat]);

        order.Lines.Count.ShouldBe(3);
        Bread(order).Quantity.ShouldBe(0m);
        Bread(order).OrderedQuantity.ShouldBe(3m, "the order still shows what was asked for");
        OrderLine added = order.Lines[2];
        added.ProductId.ShouldBe(wheat.Product);
        added.Quantity.ShouldBe(3m);
        added.OrderedQuantity.ShouldBe(0m, "nobody ordered it");
        added.UpperBound.ShouldBe(3m, "it is bounded by what was packed, whatever its product's tolerance");
        added.Replaces.ShouldBe(Bread(order).Id);
        order.Total.ShouldBe(Money.Of(14.80m, "EUR"));
        order.AuthorisationAmount.ShouldBe(Money.Of(16.30m, "EUR"), "what the customer was told does not move");

        OrderAmendedDomainEvent amended = order.DomainEvents.OfType<OrderAmendedDomainEvent>().ShouldHaveSingleItem();
        amended.Revision.ShouldBe(1);
        amended.Total.ShouldBe(Money.Of(14.80m, "EUR"));
        amended.Lines.Select(l => (l.OrderedQuantity, l.Quantity, l.Replaces))
            .ShouldBe([(2m, 1.9m, null), (3m, 0m, null), (0m, 3m, Bread(order).Id)]);
    }

    [Fact]
    public void An_addition_replaces_nothing_and_is_amended_afterwards_as_any_line_is()
    {
        Order order = AConfirmedOrder();

        order.Amend(Guid.CreateVersion7(), [(Bread(order).Id, 1m)], Now, [Wheat(quantity: 2m)]);
        OrderLine added = order.Lines[2];
        Should.Throw<DomainException>(() => order.Amend(Guid.CreateVersion7(), [(added.Id, 3m)], Now));
        order.Amend(Guid.CreateVersion7(), [(added.Id, 1m)], Now);

        added.Replaces.ShouldBeNull();
        added.Quantity.ShouldBe(1m);
        added.OrderedQuantity.ShouldBe(0m);
        order.Revision.ShouldBe(2);
    }

    [Theory]
    [InlineData(SubstitutionPolicy.Refuse)]
    [InlineData(SubstitutionPolicy.Ask)]
    public void Only_a_customer_who_allowed_it_gets_a_product_they_did_not_order(SubstitutionPolicy substitution)
    {
        Order order = AConfirmedOrder(substitution: substitution);

        Should.Throw<DomainException>(() =>
            order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 1.9m)], Now, [Wheat(replaces: Bread(order))]));

        order.Lines.Count.ShouldBe(2);
        Apples(order).Quantity.ShouldBe(2m, "the amendment is refused whole");
        order.Amendments.ShouldBeEmpty();

        order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 1.9m)], Now);
        order.Revision.ShouldBe(1, "a quantity is under no policy");
    }

    [Fact]
    public void A_substitute_is_refused_where_the_total_would_pass_the_amount_held()
    {
        // 16.30 is held, and the apples take 8.00 of it.
        Order order = AConfirmedOrder();

        Should.Throw<DomainException>(() => order.Amend(
            Guid.CreateVersion7(),
            [],
            Now,
            [Wheat(replaces: Bread(order), quantity: 1m, price: Money.Of(8.31m, "EUR"))]));
        order.Lines.Count.ShouldBe(2);

        order.Amend(
            Guid.CreateVersion7(),
            [],
            Now,
            [Wheat(replaces: Bread(order), quantity: 1m, price: Money.Of(8.30m, "EUR"))]);
        order.Total.ShouldBe(Money.Of(16.30m, "EUR"), "all of what is held, and no more");
    }

    [Fact]
    public void A_product_the_order_holds_is_a_quantity_of_its_line_and_never_a_second_line()
    {
        Order order = AConfirmedOrder();
        ProductId bread = Bread(order).ProductId;
        ProductId wheat = ProductId.New();

        // Zeroed in the same amendment, it would come back above its bound and at a new price.
        Should.Throw<DomainException>(() =>
            order.Amend(Guid.CreateVersion7(), [], Now, [Wheat(replaces: Bread(order), product: bread)]));
        Should.Throw<DomainException>(() =>
            order.Amend(Guid.CreateVersion7(), [], Now, [Wheat(quantity: 1m, product: bread)]));
        Should.Throw<DomainException>(() => order.Amend(
            Guid.CreateVersion7(),
            [(Bread(order).Id, 0m)],
            Now,
            [Wheat(quantity: 1m, product: wheat), Wheat(quantity: 1m, product: wheat)]));

        order.Lines.Count.ShouldBe(2);
    }

    [Fact]
    public void A_product_whose_line_was_zeroed_takes_a_new_line_and_the_old_one_stays_at_zero()
    {
        Order order = AConfirmedOrder();
        ProductId bread = Bread(order).ProductId;
        order.Amend(Guid.CreateVersion7(), [(Bread(order).Id, 0m)], Now);

        order.Amend(Guid.CreateVersion7(), [], Now, [Wheat(quantity: 2m, product: bread)]);

        order.Lines.Count(l => l.ProductId == bread).ShouldBe(2);
        Should.Throw<DomainException>(
            () => order.Amend(Guid.CreateVersion7(), [(Bread(order).Id, 1m)], Now),
            "the product would be on two lines with a quantity");
    }

    [Fact]
    public void A_replacement_of_an_unknown_line_or_of_one_named_already_is_refused()
    {
        Order order = AConfirmedOrder();
        OrderLine elsewhere = AConfirmedOrder().Lines[0];

        Should.Throw<DomainException>(() =>
            order.Amend(Guid.CreateVersion7(), [], Now, [Wheat(replaces: elsewhere)]));
        Should.Throw<DomainException>(() =>
            order.Amend(Guid.CreateVersion7(), [(Bread(order).Id, 1m)], Now, [Wheat(replaces: Bread(order))]));
        Should.Throw<DomainException>(() => order.Amend(
            Guid.CreateVersion7(),
            [],
            Now,
            [Wheat(replaces: Bread(order), quantity: 1m), Wheat(replaces: Bread(order), quantity: 1m)]));
    }

    [Fact]
    public void A_substitute_is_held_to_what_a_placed_line_is()
    {
        Order order = AConfirmedOrder();

        foreach (OrderAddition bad in new[]
        {
            Wheat(quantity: 0m),
            Wheat(quantity: 0.5m),
            Wheat(quantity: 1m) with { Unit = "XXX" },
            Wheat(quantity: 1m, price: Money.Of(1m, "USD"))
        })
        {
            Should.Throw<DomainException>(() =>
                order.Amend(Guid.CreateVersion7(), [(Bread(order).Id, 0m)], Now, [bad]));
        }

        order.Lines.Count.ShouldBe(2);
    }

    [Fact]
    public void An_order_whose_every_line_was_replaced_is_no_cancellation()
    {
        Order order = AConfirmedOrder();

        order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 0m)], Now, [Wheat(replaces: Bread(order))]);

        order.Total.ShouldBe(Money.Of(7.20m, "EUR"));
    }

    // Apples from one location and bread from another, or both from one, as Inventory answered.
    private static Order AnOrderFilledFrom(
        LocationId apples,
        LocationId bread,
        SubstitutionPolicy substitution = SubstitutionPolicy.Allow)
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [
                new(ProductId.New(), "KGM", 2m, Money.Of(4m, "EUR"), 0m),
                new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0m)
            ],
            "EUR",
            [],
            Now,
            substitution);
        order.ConfirmStock(
            Now,
            new Dictionary<ProductId, LocationId>
            {
                [Apples(order).ProductId] = apples,
                [Bread(order).ProductId] = bread
            });
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        order.ClearDomainEvents();
        return order;
    }

    private static LocationId ALocation() => new(Guid.CreateVersion7());

    [Fact]
    public void A_replacement_takes_the_location_of_the_line_it_replaces_and_no_other()
    {
        LocationId near = ALocation();
        LocationId far = ALocation();
        Order order = AnOrderFilledFrom(near, far);

        Should.Throw<DomainException>(() => order.Amend(
            Guid.CreateVersion7(), [], Now, [Wheat(replaces: Bread(order)) with { Location = near }]));
        order.Amend(Guid.CreateVersion7(), [], Now, [Wheat(replaces: Bread(order))]);

        order.Lines[2].Location.ShouldBe(far);
        order.DomainEvents.OfType<OrderAmendedDomainEvent>().ShouldHaveSingleItem()
            .Lines.Select(l => l.Location).ShouldBe([near, far, far]);
    }

    [Fact]
    public void An_addition_takes_the_orders_one_location()
    {
        LocationId only = ALocation();
        Order order = AnOrderFilledFrom(only, only);

        order.Amend(Guid.CreateVersion7(), [(Bread(order).Id, 1m)], Now, [Wheat(quantity: 1m)]);

        order.Lines[2].Location.ShouldBe(only);
    }

    [Fact]
    public void An_addition_names_one_of_the_orders_locations_where_it_has_several()
    {
        LocationId near = ALocation();
        LocationId far = ALocation();
        Order order = AnOrderFilledFrom(near, far);

        Should.Throw<DomainException>(
            () => order.Amend(Guid.CreateVersion7(), [(Bread(order).Id, 1m)], Now, [Wheat(quantity: 1m)]),
            "nothing says which of the two it was taken from");
        Should.Throw<DomainException>(
            () => order.Amend(
                Guid.CreateVersion7(),
                [(Bread(order).Id, 1m)],
                Now,
                [Wheat(quantity: 1m) with { Location = ALocation() }]),
            "nothing of the order is there");
        order.Amend(
            Guid.CreateVersion7(),
            [(Bread(order).Id, 1m)],
            Now,
            [Wheat(quantity: 1m) with { Location = far }]);

        order.Lines[2].Location.ShouldBe(far);
    }

    [Fact]
    public void A_product_changes_location_in_two_amendments_and_never_in_one()
    {
        LocationId near = ALocation();
        LocationId far = ALocation();
        Order order = AnOrderFilledFrom(near, far);
        OrderLine first = Bread(order);
        order.Amend(Guid.CreateVersion7(), [(first.Id, 0m)], Now);
        order.Amend(
            Guid.CreateVersion7(), [], Now, [Wheat(quantity: 1m, product: first.ProductId) with { Location = near }]);
        OrderLine second = order.Lines[2];

        Should.Throw<DomainException>(
            () => order.Amend(Guid.CreateVersion7(), [(second.Id, 0m), (first.Id, 1m)], Now),
            "Inventory would leave it held where the second line is");
        order.Amend(Guid.CreateVersion7(), [(second.Id, 0m)], Now);
        order.Amend(Guid.CreateVersion7(), [(first.Id, 1m)], Now);

        first.Quantity.ShouldBe(1m);
    }

    [Fact]
    public void An_order_whose_lines_say_no_location_takes_an_addition_that_says_none()
    {
        Order order = AConfirmedOrder();

        Should.Throw<DomainException>(() => order.Amend(
            Guid.CreateVersion7(),
            [(Bread(order).Id, 1m)],
            Now,
            [Wheat(quantity: 1m) with { Location = ALocation() }]));
        order.Amend(Guid.CreateVersion7(), [(Bread(order).Id, 1m)], Now, [Wheat(quantity: 1m)]);

        order.Lines[2].Location.ShouldBeNull("it was confirmed before a line had a location");
    }

    [Fact]
    public void An_accepted_proposal_puts_its_line_where_the_proposal_did()
    {
        LocationId near = ALocation();
        LocationId far = ALocation();
        Order order = AnOrderFilledFrom(near, far, SubstitutionPolicy.Ask);
        var proposal = Guid.CreateVersion7();

        order.Propose(proposal, [], Now, TimeSpan.FromMinutes(5), [Wheat(replaces: Bread(order))]);
        order.AcceptProposal(new ProposalId(proposal), Now, TimeSpan.FromMinutes(5));

        order.Lines[2].Location.ShouldBe(far);
    }

    [Fact]
    public void An_amendment_leaving_every_line_at_zero_is_refused_as_a_cancellation()
    {
        Order order = AConfirmedOrder();

        Should.Throw<DomainException>(() =>
            order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 0m), (Bread(order).Id, 0m)], Now));

        order.Status.ShouldBe(OrderStatus.Confirmed);
    }
}
