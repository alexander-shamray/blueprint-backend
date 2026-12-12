using Common.Application;
using Common.Domain;
using Ordering.Application.Orders;
using Ordering.Application.Orders.AmendOrder;
using Ordering.Application.Orders.CancelOrder;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>ADR-319's command: which refusal §9.8 retries, and which it acks.</summary>
public class AmendOrderHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    private readonly Dictionary<OrderId, Order> _orders = [];

    [Fact]
    public async Task A_confirmed_order_is_amended_at_the_handlers_clock()
    {
        Order order = Confirmed();

        Result result = await Amend(order, Guid.CreateVersion7(), 1.9m);

        result.IsSuccess.ShouldBeTrue();
        order.Lines[0].Quantity.ShouldBe(1.9m);
        order.DomainEvents.OfType<OrderAmendedDomainEvent>().ShouldHaveSingleItem().OccurredAt.ShouldBe(Now);
    }

    [Fact]
    public async Task A_repeat_after_the_packing_succeeds_and_changes_nothing()
    {
        Order order = Confirmed();
        Guid amendment = Guid.CreateVersion7();
        await Amend(order, amendment, 1.9m);
        order.MarkPacked(Now);

        Result result = await Amend(order, amendment, 1.9m);

        result.IsSuccess.ShouldBeTrue("the order already applied it, so the redelivery is no fault");
        order.DomainEvents.OfType<OrderAmendedDomainEvent>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Amending_an_unconfirmed_order_is_retryable()
    {
        Order order = Placed();
        order.ConfirmStock(Now);

        Result result = await Amend(order, Guid.CreateVersion7(), 1.9m);

        result.Error.ShouldBe(OrderErrors.NotConfirmed);
        result.Error.Type.ShouldBe(ErrorType.Unavailable, "the confirmation is in flight, which time fixes");
    }

    [Fact]
    public async Task Amending_a_packed_order_is_a_rejection()
    {
        Order order = Confirmed();
        order.MarkPacked(Now);

        Result result = await Amend(order, Guid.CreateVersion7(), 1.9m);

        result.Error.ShouldBe(OrderErrors.NotAmendable);
        result.Error.Type.ShouldBe(ErrorType.Rule);
    }

    [Fact]
    public async Task An_amendment_breaking_a_rule_of_the_order_is_a_rejection()
    {
        Order order = Confirmed();

        Result result = await Amend(order, Guid.CreateVersion7(), 2.5m);

        result.Error.ShouldBe(
            OrderErrors.AmendmentRefused("An amended quantity is at most the line's upper bound."),
            "2.5 kg is above the line's bound of 2.2");
        result.Error.Type.ShouldBe(ErrorType.Rule);
        order.Status.ShouldBe(OrderStatus.Confirmed);
    }

    [Fact]
    public async Task Amending_an_order_that_does_not_exist_is_not_found()
    {
        Result result = await Handler().HandleAsync(
            new AmendOrderCommand(Guid.CreateVersion7(), Guid.CreateVersion7(), [], CommandOrigin.System),
            TestContext.Current.CancellationToken);

        result.Error.ShouldBe(OrderErrors.NotFound);
    }

    private Task<Result> Amend(Order order, Guid amendment, decimal quantity) =>
        Handler().HandleAsync(
            new AmendOrderCommand(
                order.Id.Value,
                amendment,
                [new AmendedQuantity(order.Lines[0].Id.Value, quantity)],
                CommandOrigin.System),
            TestContext.Current.CancellationToken);

    // Off the queue there is no principal, and no claim is asked for (ADR-330).
    private AmendOrderHandler Handler() =>
        new(new Orders(_orders), TestUser.Nobody, new FixedClock(Now), new OrderFulfilmentOptions());

    // Two kilograms at 4.00, bound 2.2 by a tenth's tolerance.
    private Order Placed()
    {
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [(ProductId.New(), "KGM", 2m, Money.Of(4m, "EUR"), 0.1m)],
            "EUR",
            [],
            Now);
        _orders[order.Id] = order;
        return order;
    }

    private Order Confirmed()
    {
        Order order = Placed();
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("psp-1"), Now);
        return order;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Orders(Dictionary<OrderId, Order> orders) : IOrderRepository
    {
        public Task<Order?> GetAsync(OrderId id, CancellationToken ct) =>
            Task.FromResult(orders.GetValueOrDefault(id));

        public void Add(Order order) => orders[order.Id] = order;
    }
}
