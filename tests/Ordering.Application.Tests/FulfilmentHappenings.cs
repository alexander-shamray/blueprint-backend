using Common.Contracts.Ordering.V1;
using Ordering.Application.Fulfilment;
using Ordering.Infrastructure.Messaging;

namespace Ordering.Application.Tests;

/// <summary>One of everything that may happen to an order's fulfilment, named as the machine names it (§9.6).</summary>
public static class FulfilmentHappenings
{
    internal static readonly Guid Order = Guid.Parse("7c1f0b6f-1a01-4b57-9d0c-5d0f3f523c0e");

    /// <summary>§9.6's own delays, as the machine hands them over.</summary>
    internal static readonly FulfilmentDelays Delays = new(
        Stock: OrderFulfilmentSaga.StockTimeoutDelay,
        Payment: OrderFulfilmentSaga.PaymentTimeoutDelay,
        PaymentEnd: OrderFulfilmentSaga.PaymentEndTimeoutDelay,
        Confirmation: OrderFulfilmentSaga.ConfirmationTimeoutDelay,
        Release: OrderFulfilmentSaga.ReleaseTimeoutDelay,
        Despatch: OrderFulfilmentSaga.DespatchTimeoutDelay);

    internal static readonly IReadOnlyDictionary<string, object> All = new Dictionary<string, object>
    {
        ["OrderPlaced"] = SagaContracts.OrderPlaced(Order, OrderFulfilmentSagaHarness.Customer),
        ["StockReserved"] = SagaContracts.StockReserved(Order),
        ["StockReservationFailed"] = SagaContracts.StockReservationFailed(Order),
        ["PaymentAuthorised"] = SagaContracts.PaymentAuthorised(Order, "psp-ref"),
        ["PaymentDeclined"] = SagaContracts.PaymentDeclined(Order, "card_declined"),
        ["StockReleased"] = SagaContracts.StockReleased(Order),
        ["ShipmentDispatched"] = SagaContracts.ShipmentDispatched(Order, "TRACK-1"),
        ["OrderCancelled"] = SagaContracts.OrderCancelled(
            Order,
            OrderFulfilmentSagaHarness.Customer,
            CancelReasons.CustomerRequest),
        ["OrderConfirmed"] = SagaContracts.OrderConfirmed(Order, OrderFulfilmentSagaHarness.Customer),
        ["OrderPriceHoldExtended"] = SagaContracts.OrderPriceHoldExtended(Order, SagaContracts.Occurred),
        ["OrderPricesMoved"] = SagaContracts.OrderPricesMoved(Order),
        ["PaymentAttemptEnded"] = SagaContracts.PaymentAttemptEnded(Order),
        ["OrderPriceProposed"] = SagaContracts.OrderPriceProposed(Order, SagaContracts.Occurred),
        ["OrderRepriced"] = SagaContracts.OrderRepriced(Order, SagaContracts.Occurred),
        ["StockTimeout.Received"] = new TimerRanOut(FulfilmentTimer.Stock),
        ["PaymentTimeout.Received"] = new TimerRanOut(FulfilmentTimer.Payment),
        ["PaymentEndTimeout.Received"] = new TimerRanOut(FulfilmentTimer.PaymentEnd),
        ["PriceTimeout.Received"] = new TimerRanOut(FulfilmentTimer.Price),
        ["ConfirmationTimeout.Received"] = new TimerRanOut(FulfilmentTimer.Confirmation),
        ["DespatchTimeout.Received"] = new TimerRanOut(FulfilmentTimer.Despatch),
        ["ReleaseTimeout.Received"] = new TimerRanOut(FulfilmentTimer.Release)
    };

    /// <summary>Every pair of state and event a fulfilment does not refuse, for §12.1's coverage test.</summary>
    public static IEnumerable<(string State, string Event)> Accepted() =>
        from stage in Enum.GetValues<FulfilmentStage>()
        from name in All.Keys
        where Answer(stage, name) is not FulfilmentAnswer.Refused
        select ($"{stage}", name);

    internal static FulfilmentAnswer Answer(FulfilmentStage stage, string name) =>
        new OrderFulfilmentDecisions(Delays).Decide(At(stage), All[name], SagaContracts.Occurred).Answer;

    /// <summary>An order resting in a stage, with what every order there holds.</summary>
    internal static OrderFulfilment At(FulfilmentStage stage) => new()
    {
        OrderId = Order,
        Stage = stage,
        StartedAt = SagaContracts.Occurred,
        Total = SagaContracts.Total,
        AuthorisationAmount = SagaContracts.Total,
        Currency = SagaContracts.Currency,
        CancelReason = stage is FulfilmentStage.Compensating ? CancelReasons.CustomerRequest : null
    };
}
