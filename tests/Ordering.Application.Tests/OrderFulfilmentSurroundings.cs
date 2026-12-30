using Common.Contracts.Inventory.V1;
using Common.Contracts.Inventory.V2;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Shipping.V1;
using Common.TestSupport;
using Ordering.Domain.Orders;

namespace Ordering.Application.Tests;

/// <summary>The services round §9.6's saga for one order whose price is held to no time, and its customer.</summary>
/// <remarks>
/// Models, so a sequence found is confirmed on the services themselves before it is called a loss. Left out: a service
/// that never answers, packing as a step of its own (ADR-314), a held price (ADR-413) and a duplicate delivery (§9.5).
/// </remarks>
internal sealed class OrderFulfilmentSurroundings : ISagaSurroundings<OrderFulfilmentWorld>
{
    private const string Inventory = "inventory";

    private const string Payments = "payments";

    private const string Shipping = "shipping";

    private const string OrderingStock = "ordering-stock-events";

    private static readonly Guid Order = Guid.Parse("5d0f3f52-3c0e-4b57-9d0c-7c1f0b6f1a01");

    private readonly StockReserved _reserved = SagaContracts.StockReserved(Order);

    private readonly StockReservationFailed _refused = SagaContracts.StockReservationFailed(Order);

    private readonly StockReleased _released = SagaContracts.StockReleased(Order);

    private readonly PaymentAuthorised _authorised = SagaContracts.PaymentAuthorised(Order, "pay_1");

    private readonly PaymentDeclined _declined = SagaContracts.PaymentDeclined(Order, "card_declined");

    private readonly OrderConfirmed _confirmed =
        SagaContracts.OrderConfirmed(Order, OrderFulfilmentSagaHarness.Customer);

    private readonly OrderCancelled _cancelledByCustomer = SagaContracts.OrderCancelled(
        Order,
        OrderFulfilmentSagaHarness.Customer,
        CancelReasons.CustomerRequest);

    private readonly ShipmentDispatched _dispatched = SagaContracts.ShipmentDispatched(Order, "TRACK-1");

    /// <summary>Whether <c>MarkOrderShipped</c> on a cancelled order raises its review (ADR-437).</summary>
    public bool ReviewsDespatchOfCancelled { get; init; } = true;

    public OrderFulfilmentWorld Start { get; } = new(
        OrderStatus.AwaitingStock,
        StockHold.None,
        PaymentHold.None,
        Parcel.None,
        IsReviewed: false);

    public object Opening { get; } = SagaContracts.OrderPlaced(Order, OrderFulfilmentSagaHarness.Customer);

    public IEnumerable<string> SubscribersTo(object message) =>
        message switch
        {
            OrderCancelled => [Inventory, Payments, Shipping],
            // Standing for OrderPacked, which the order raises in the same unit of work (ADR-314).
            OrderConfirmed => [Shipping],
            StockReserved => [OrderingStock],
            _ => []
        };

    public IEnumerable<SagaReaction<OrderFulfilmentWorld>> Receive(
        OrderFulfilmentWorld world,
        string recipient,
        object message) =>
        (recipient, message) switch
        {
            (_, ReserveStock) => Reserve(world),
            (_, ReleaseStock) or (Inventory, OrderCancelled) => [Release(world)],
            (_, AuthorisePayment) => Authorise(world),
            (Payments, OrderCancelled) =>
            [
                new("voids, and refuses a later request", world with { Payment = PaymentHold.Ended })
            ],
            (Shipping, OrderConfirmed) =>
            [
                world.Parcel is Parcel.None
                    ? new("books the parcel", world with { Parcel = Parcel.Booked })
                    : new("books nothing", world)
            ],
            (Shipping, OrderCancelled) =>
            [
                world.Parcel is Parcel.Gone
                    ? new("is too late to stop the parcel", world)
                    : new("voids the parcel", world with { Parcel = Parcel.Voided })
            ],
            (OrderingStock, StockReserved) =>
            [
                world.Order is OrderStatus.AwaitingStock
                    ? new("awaits payment", world with { Order = OrderStatus.AwaitingPayment })
                    : new("changes nothing", world)
            ],
            (_, ConfirmOrder) => Confirm(world),
            (_, CancelOrder cancel) => [Cancel(world, cancel)],
            (_, MarkOrderShipped) => Ship(world),
            (_, FlagOrderForReview flag) => [new($"raises {flag.Reason}", world with { IsReviewed = true })],
            _ => throw new InvalidOperationException($"Nobody models {message.GetType().Name} at {recipient}.")
        };

    public IEnumerable<SagaReaction<OrderFulfilmentWorld>> Act(OrderFulfilmentWorld world)
    {
        if (world.Order is not (OrderStatus.Cancelled or OrderStatus.Shipped))
        {
            yield return new(
                "the customer cancels",
                world with { Order = OrderStatus.Cancelled },
                _cancelledByCustomer);
        }

        if (world.Parcel is Parcel.Booked)
            yield return new("the carrier takes the parcel", world with { Parcel = Parcel.Gone }, _dispatched);
    }

    private IEnumerable<SagaReaction<OrderFulfilmentWorld>> Reserve(OrderFulfilmentWorld world) =>
        world.Stock is StockHold.None
            ?
            [
                new("holds the stock", world with { Stock = StockHold.Held }, _reserved),
                new("has too little", world with { Stock = StockHold.Refused }, _refused)
            ]
            // A reserve that follows its release is answered by the release (ADR-024).
            : [new("answers with the release", world, _released)];

    private SagaReaction<OrderFulfilmentWorld> Release(OrderFulfilmentWorld world) =>
        new(
            "releases the stock",
            world with { Stock = world.Stock is StockHold.Refused ? StockHold.Refused : StockHold.Released },
            _released);

    private IEnumerable<SagaReaction<OrderFulfilmentWorld>> Authorise(OrderFulfilmentWorld world) =>
        world.Payment is PaymentHold.Ended
            ? [new("declines, as the order is cancelled", world, _declined)]
            :
            [
                new("authorises", world with { Payment = PaymentHold.Authorised }, _authorised),
                new("declines", world with { Payment = PaymentHold.Declined }, _declined)
            ];

    private IEnumerable<SagaReaction<OrderFulfilmentWorld>> Confirm(OrderFulfilmentWorld world) =>
        world.Order switch
        {
            // Unavailable, which the endpoint's backoff waits through (§9.8).
            OrderStatus.AwaitingStock => [],
            OrderStatus.AwaitingPayment =>
            [
                new("confirms the order", world with { Order = OrderStatus.Packed }, _confirmed)
            ],
            _ => [new("refuses to confirm", world)]
        };

    private static SagaReaction<OrderFulfilmentWorld> Cancel(OrderFulfilmentWorld world, CancelOrder cancel) =>
        world.Order is OrderStatus.Cancelled or OrderStatus.Shipped
            ? new("cancels nothing", world)
            : new(
                "cancels the order",
                world with { Order = OrderStatus.Cancelled },
                Echo(cancel.Reason));

    // One id for every echo, since a fresh one would make each a message of its own to the search.
    private static OrderCancelled Echo(string reason)
    {
        OrderCancelled echo = SagaContracts.OrderCancelled(
            Order,
            OrderFulfilmentSagaHarness.Customer,
            reason,
            CancelOrigins.Workflow);

        return echo with { MessageId = Order };
    }

    private IEnumerable<SagaReaction<OrderFulfilmentWorld>> Ship(OrderFulfilmentWorld world) =>
        world.Order switch
        {
            OrderStatus.AwaitingStock or OrderStatus.AwaitingPayment => [],
            OrderStatus.Packed => [new("marks it shipped", world with { Order = OrderStatus.Shipped })],
            OrderStatus.Cancelled when ReviewsDespatchOfCancelled =>
            [
                new("raises a review of the cancelled order", world with { IsReviewed = true })
            ],
            _ => [new("refuses to ship", world)]
        };
}

/// <summary>What the services hold of one order.</summary>
internal sealed record OrderFulfilmentWorld(
    OrderStatus Order,
    StockHold Stock,
    PaymentHold Payment,
    Parcel Parcel,
    bool IsReviewed);

internal enum StockHold
{
    None,
    Held,
    Refused,
    Released
}

internal enum PaymentHold
{
    None,
    Authorised,
    Declined,
    Ended
}

internal enum Parcel
{
    None,
    Booked,
    Voided,
    Gone
}
