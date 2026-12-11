using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary><see cref="Order.Amend"/>: a confirmed order moved to what was packed (ADR-319).</summary>
public class OrderAmendmentTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    // Apples by the kilogram at 4.00 with a tenth's tolerance, bound 2.2 kg; bread by the piece at 2.50, bound 3.
    private static Order AConfirmedOrder(decimal? held = null)
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [
                (ProductId.New(), "KGM", 2m, Money.Of(4m, "EUR"), 0.1m),
                (ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0.1m)
            ],
            "EUR",
            [],
            Now);
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now, held);
        order.ClearDomainEvents();
        return order;
    }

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
            [(ProductId.New(), "KGM", 2m, Money.Of(4m, "EUR"), 0.1m)],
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
    public void An_amendment_leaving_every_line_at_zero_is_refused_as_a_cancellation()
    {
        Order order = AConfirmedOrder();

        Should.Throw<DomainException>(() =>
            order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 0m), (Bread(order).Id, 0m)], Now));

        order.Status.ShouldBe(OrderStatus.Confirmed);
    }
}
