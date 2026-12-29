using Common.Application;
using Common.Domain;
using Ordering.Application.Orders;
using Ordering.Application.Orders.CancelUnfilledOrder;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>ADR-394's command: which refusal §9.8 retries, and which it acks.</summary>
public class CancelUnfilledOrderHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);

    private readonly InMemoryOrders _orders = new();

    [Fact]
    public async Task A_confirmed_order_is_ended_at_the_handlers_clock_and_a_repeat_is_no_fault()
    {
        Order order = Confirmed();

        (await Cancel(order.Id.Value)).IsSuccess.ShouldBeTrue();
        (await Cancel(order.Id.Value)).IsSuccess.ShouldBeTrue("a repeated command changes nothing");

        order.Status.ShouldBe(OrderStatus.Cancelled);
        order.DomainEvents.OfType<OrderCancelledDomainEvent>().ShouldHaveSingleItem().OccurredAt.ShouldBe(Now);
    }

    [Fact]
    public async Task An_unconfirmed_order_is_retryable()
    {
        Order order = _orders.AwaitingPayment();

        Result result = await Cancel(order.Id.Value);

        result.Error.ShouldBe(OrderErrors.NotConfirmed);
        result.Error.Type.ShouldBe(ErrorType.Unavailable, "the confirmation is in flight, which time fixes");
        order.Status.ShouldBe(OrderStatus.AwaitingPayment);
    }

    [Fact]
    public async Task A_packed_order_is_a_rejection()
    {
        Order order = Confirmed();
        order.MarkPacked(Now);

        Result result = await Cancel(order.Id.Value);

        result.Error.ShouldBe(OrderErrors.NotUnfilled);
        result.Error.Type.ShouldBe(ErrorType.Rule);
        order.Status.ShouldBe(OrderStatus.Packed);
    }

    [Fact]
    public async Task An_order_whose_customer_is_being_asked_is_a_rejection()
    {
        Order order = Confirmed();
        order.Propose(
            Guid.CreateVersion7(),
            [(order.Lines[0].Id, order.Lines[0].Quantity + 1)],
            Now,
            TimeSpan.FromMinutes(5),
            mayExceedHeld: true);

        Result result = await Cancel(order.Id.Value);

        result.Error.ShouldBe(OrderErrors.ProposalOpen);
        order.Status.ShouldBe(OrderStatus.Confirmed);
    }

    [Fact]
    public async Task An_order_amended_since_the_sender_decided_is_a_rejection_until_it_has_followed_that()
    {
        Order order = Confirmed();
        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 1m)], Now);

        Result behind = await Cancel(order.Id.Value, revision: 0);

        behind.Error.ShouldBe(OrderErrors.MovedOn);
        behind.Error.Type.ShouldBe(ErrorType.Rule, "a retry would state the same revision");
        order.Status.ShouldBe(OrderStatus.Confirmed);

        (await Cancel(order.Id.Value, revision: 1)).IsSuccess.ShouldBeTrue();
        order.Status.ShouldBe(OrderStatus.Cancelled);
    }

    [Fact]
    public async Task A_sender_that_names_no_revision_ends_an_amended_order_as_before()
    {
        Order order = Confirmed();
        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 1m)], Now);

        (await Cancel(order.Id.Value)).IsSuccess.ShouldBeTrue();

        order.Status.ShouldBe(OrderStatus.Cancelled);
    }

    [Fact]
    public async Task A_cancelled_order_answers_a_revision_it_has_passed_as_it_answers_any_repeat()
    {
        Order order = Confirmed();
        order.Amend(Guid.CreateVersion7(), [(order.Lines[0].Id, 1m)], Now);
        order.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, Now);

        (await Cancel(order.Id.Value, revision: 0)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task An_order_that_does_not_exist_is_not_found() =>
        (await Cancel(Guid.CreateVersion7())).Error.ShouldBe(OrderErrors.NotFound);

    private Order Confirmed()
    {
        Order order = _orders.AwaitingPayment();
        order.ConfirmPayment(PaymentReference.Of("psp-1"), Now);
        return order;
    }

    private Task<Result> Cancel(Guid orderId, int? revision = null) =>
        new CancelUnfilledOrderHandler(_orders, new FixedClock(Now))
            .HandleAsync(new CancelUnfilledOrderCommand(orderId, revision), TestContext.Current.CancellationToken);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class InMemoryOrders : IOrderRepository
    {
        private readonly Dictionary<OrderId, Order> _orders = [];

        public Order AwaitingPayment()
        {
            Order order = Order.Place(
                new CustomerId(Guid.CreateVersion7()),
                Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
                [new(ProductId.New(), UnitsOfMeasure.Piece, 2m, Money.Of(10m, "EUR"), 0m)],
                "EUR",
                [],
                Now);
            order.ConfirmStock(Now);
            Add(order);
            return order;
        }

        public Task<Order?> GetAsync(OrderId id, CancellationToken ct) =>
            Task.FromResult(_orders.GetValueOrDefault(id));

        public void Add(Order order) => _orders[order.Id] = order;
    }
}
