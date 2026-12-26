using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary><see cref="Order.CancelUnfilled"/>: an order nothing of which was found ends while it could still be
/// amended (ADR-394).</summary>
public class OrderUnfilledTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    [Fact]
    public void A_confirmed_order_ends_out_of_stock_by_the_workflow_and_a_repeat_changes_nothing()
    {
        Order order = AConfirmedOrder();

        order.CancelUnfilled(Now);
        order.CancelUnfilled(Now.AddMinutes(1));

        order.Status.ShouldBe(OrderStatus.Cancelled);
        OrderCancelledDomainEvent raised =
            order.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<OrderCancelledDomainEvent>();
        raised.Reason.ShouldBe(CancellationReason.OutOfStock);
        raised.Origin.ShouldBe(CancellationOrigin.Workflow);
        raised.OccurredAt.ShouldBe(Now);
    }

    [Fact]
    public void One_its_customer_cancelled_first_keeps_their_cancellation()
    {
        Order order = AConfirmedOrder();
        order.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, Now);

        order.CancelUnfilled(Now.AddMinutes(1));

        order.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<OrderCancelledDomainEvent>()
            .Reason.ShouldBe(CancellationReason.CustomerRequest);
    }

    [Fact]
    public void An_order_not_yet_confirmed_or_already_packed_is_refused()
    {
        Order placed = APlacedOrder();
        Should.Throw<DomainException>(() => placed.CancelUnfilled(Now));
        placed.Status.ShouldBe(OrderStatus.AwaitingStock);

        Order packed = AConfirmedOrder();
        packed.MarkPacked(Now);
        Should.Throw<DomainException>(() => packed.CancelUnfilled(Now));
        packed.Status.ShouldBe(OrderStatus.Packed);
    }

    [Fact]
    public void An_order_whose_customer_is_being_asked_is_refused_until_they_answer()
    {
        Order order = AConfirmedOrder();
        order.Propose(Guid.CreateVersion7(), [(order.Lines[0].Id, 3m)], Now, Timeout, mayExceedHeld: true);
        ProposalId proposal = order.OpenProposal.ShouldNotBeNull().Id;

        Should.Throw<DomainException>(() => order.CancelUnfilled(Now));
        order.Status.ShouldBe(OrderStatus.Confirmed);

        order.DeclineProposal(proposal, Now);
        order.CancelUnfilled(Now);
        order.Status.ShouldBe(OrderStatus.Cancelled);
    }

    private static Order APlacedOrder() =>
        Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), UnitsOfMeasure.Piece, 2m, Money.Of(10m, "EUR"), 0m)],
            "EUR",
            [],
            Now);

    private static Order AConfirmedOrder()
    {
        Order order = APlacedOrder();
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        order.ClearDomainEvents();
        return order;
    }
}
