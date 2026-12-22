using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary><see cref="Order.SetBatches"/>: what a confirmed order's line was packed from (ADR-359).</summary>
public class OrderLineBatchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    // Two kilograms of apples, whose bound is 2.2, and three loaves.
    private static Order AnOrder(bool confirmed = true)
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [
                new(ProductId.New(), "KGM", 2m, Money.Of(4m, "EUR"), 0.1m),
                new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0m)
            ],
            "EUR",
            [],
            Now);
        if (confirmed)
        {
            order.ConfirmStock(Now);
            order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        }

        order.ClearDomainEvents();
        return order;
    }

    private static OrderLine Apples(Order order) => order.Lines[0];

    private static OrderLine Bread(Order order) => order.Lines[1];

    [Fact]
    public void The_last_batches_said_stand_and_they_move_no_quantity_and_raise_nothing()
    {
        Order order = AnOrder();

        order.SetBatches(Apples(order).Id, [new("A", 1m)]);
        order.SetBatches(Apples(order).Id, [new("B", 1.25m), new("C", 0.75m)]);
        order.SetBatches(Apples(order).Id, [new("B", 1.25m), new("C", 0.75m)]);

        Apples(order).Batches.ShouldBe([new("B", 1.25m), new("C", 0.75m)]);
        Bread(order).Batches.ShouldBeEmpty();
        Apples(order).Quantity.ShouldBe(2m);
        order.Revision.ShouldBe(0);
        order.DomainEvents.ShouldBeEmpty();

        order.SetBatches(Apples(order).Id, []);
        Apples(order).Batches.ShouldBeEmpty("a packer who scanned the wrong shelf says none");
    }

    [Fact]
    public void Batches_may_say_less_than_the_line_and_never_more()
    {
        Order order = AnOrder();

        order.SetBatches(Bread(order).Id, [new("A", 1m)]);

        Refused(order, Bread(order), new("A", 2m), new("B", 2m));
        Refused(order, Bread(order), new("A", decimal.MaxValue), new("B", decimal.MaxValue));
        Bread(order).Batches.ShouldBe([new("A", 1m)], "a refusal changes nothing");
    }

    [Fact]
    public void A_batch_has_a_code_of_its_own_and_a_quantity_the_unit_allows()
    {
        Order order = AnOrder();

        Refused(order, Bread(order), new LineBatch("A", 1m), new LineBatch("A", 1m));
        Refused(order, Bread(order), new LineBatch(" ", 1m));
        Refused(order, Bread(order), new LineBatch(new string('a', LineBatch.MaxCodeLength + 1), 1m));
        Refused(order, Bread(order), new LineBatch("A", 0m));
        Refused(order, Bread(order), new LineBatch("A", -1m), new LineBatch("B", 1m));
        Refused(order, Bread(order), new LineBatch("A", 0.5m));
        order.SetBatches(Bread(order).Id, [new("a", 1m), new("A", 1m)]);
    }

    [Fact]
    public void An_amendment_under_what_the_batches_say_drops_them_and_one_that_covers_them_keeps_them()
    {
        Order order = AnOrder();
        order.SetBatches(Apples(order).Id, [new("A", 1.5m)]);
        order.SetBatches(Bread(order).Id, [new("B", 3m)]);

        order.Amend(Guid.CreateVersion7(), [(Apples(order).Id, 1.5m), (Bread(order).Id, 2m)], Now);

        Apples(order).Batches.ShouldBe([new("A", 1.5m)]);
        Bread(order).Batches.ShouldBeEmpty("nothing says which of the three went back");
    }

    [Fact]
    public void The_packed_event_carries_them_and_nothing_changes_them_after_it()
    {
        Order order = AnOrder();
        order.SetBatches(Bread(order).Id, [new("B", 3m)]);

        order.MarkPacked(Now);

        order.DomainEvents.OfType<OrderPackedDomainEvent>().ShouldHaveSingleItem()
            .Lines.Select(l => l.Batches!.Count).ShouldBe([0, 1]);
        Refused(order, Bread(order), new LineBatch("A", 1m));
    }

    [Fact]
    public void Only_a_confirmed_orders_own_line_takes_batches()
    {
        Order waiting = AnOrder(confirmed: false);
        Refused(waiting, Bread(waiting), new LineBatch("A", 1m));

        Should.Throw<DomainException>(() => AnOrder().SetBatches(OrderLineId.New(), []));
    }

    private static void Refused(Order order, OrderLine line, params LineBatch[] batches) =>
        Should.Throw<DomainException>(() => order.SetBatches(line.Id, batches));
}
