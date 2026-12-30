using Common.Application;
using Common.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Ordering.Application.Orders;
using Ordering.Application.Orders.CancelOrder;
using Ordering.Application.Orders.ConfirmOrder;
using Ordering.Application.Orders.MarkOrderPacked;
using Ordering.Application.Orders.MarkOrderShipped;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>ADR-314's step: off, the confirmation packs; on, the order waits for <c>MarkOrderPacked</c>.</summary>
public class PackingStepHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    private readonly InMemoryOrders _orders = new();

    [Fact]
    public async Task Off_the_confirmation_packs_the_order_in_its_own_unit_of_work()
    {
        Order order = _orders.AwaitingPayment();

        Result result = await Confirm(order, packingStep: false);

        result.IsSuccess.ShouldBeTrue();
        order.Status.ShouldBe(OrderStatus.Packed);
        order.DomainEvents.Select(e => e.GetType()).TakeLast(2).ShouldBe(
            [typeof(OrderConfirmedDomainEvent), typeof(OrderPackedDomainEvent)]);
    }

    [Fact]
    public async Task On_the_order_waits_confirmed_until_it_is_marked_packed()
    {
        Order order = _orders.AwaitingPayment();

        await Confirm(order, packingStep: true);
        order.Status.ShouldBe(OrderStatus.Confirmed);
        order.DomainEvents.OfType<OrderPackedDomainEvent>().ShouldBeEmpty();

        (await Pack(order.Id.Value)).IsSuccess.ShouldBeTrue();
        (await Pack(order.Id.Value)).IsSuccess.ShouldBeTrue("a repeated command changes nothing and is no fault");

        order.Status.ShouldBe(OrderStatus.Packed);
        order.DomainEvents.OfType<OrderPackedDomainEvent>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Packing_an_unconfirmed_order_is_retryable()
    {
        Order order = _orders.AwaitingPayment();

        Result result = await Pack(order.Id.Value);

        result.Error.ShouldBe(OrderErrors.NotConfirmed);
        result.Error.Type.ShouldBe(ErrorType.Unavailable, "the confirmation is in flight, which time fixes");
    }

    [Fact]
    public async Task Packing_a_cancelled_order_is_a_rejection()
    {
        Order order = _orders.AwaitingPayment();
        order.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, Now);

        Result result = await Pack(order.Id.Value);

        result.Error.ShouldBe(OrderErrors.NotPackable);
        result.Error.Type.ShouldBe(ErrorType.Rule);
    }

    [Fact]
    public async Task Packing_an_order_that_does_not_exist_is_not_found() =>
        (await Pack(Guid.CreateVersion7())).Error.ShouldBe(OrderErrors.NotFound);

    [Fact]
    public async Task A_despatch_of_an_order_confirmed_before_the_step_packs_it_first()
    {
        Order order = _orders.AwaitingPayment();
        await Confirm(order, packingStep: true);

        Result result = await Ship(order.Id.Value);

        result.IsSuccess.ShouldBeTrue();
        order.Status.ShouldBe(OrderStatus.Shipped);
        order.DomainEvents.Select(e => e.GetType()).TakeLast(2).ShouldBe(
            [typeof(OrderPackedDomainEvent), typeof(OrderShippedDomainEvent)]);
    }

    private Task<Result> Confirm(Order order, bool packingStep) =>
        new ConfirmOrderHandler(
                _orders,
                Clock(),
                new OrderFulfilmentOptions { PackingStep = packingStep })
            .HandleAsync(
                new ConfirmOrderCommand(order.Id.Value, PaymentReference.Of("psp-1")),
                TestContext.Current.CancellationToken);

    private Task<Result> Pack(Guid orderId) =>
        new MarkOrderPackedHandler(_orders, TestUser.Nobody, Clock(), new OrderFulfilmentOptions())
            .HandleAsync(
                new MarkOrderPackedCommand(orderId, CommandOrigin.System),
                TestContext.Current.CancellationToken);

    private Task<Result> Ship(Guid orderId) =>
        new MarkOrderShippedHandler(
                _orders,
                new UnusedUnitOfWork(),
                Clock(),
                NullLogger<MarkOrderShippedHandler>.Instance)
            .HandleAsync(
                new MarkOrderShippedCommand(orderId, TrackingNumber.Of("TRK-1")),
                TestContext.Current.CancellationToken);

    private static FixedClock Clock() => new(Now);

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
                [new(ProductId.New(), UnitsOfMeasure.Piece, 1m, Money.Of(10m, "EUR"), 0m)],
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
