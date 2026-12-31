using MassTransit;
using Ordering.Application.Fulfilment;
using Ordering.Infrastructure.Messaging;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>§9.6's saga read without running it: the states, events and schedules the machine declares, and what the
/// decisions accept of them.</summary>
[Collection(nameof(OrderFulfilmentSagaCollection))]
public class OrderFulfilmentSagaDefinitionTests
{
    [Fact]
    public void The_machine_declares_the_states_the_chapter_draws_and_no_others()
    {
        // Cancelled and Shipped are outcomes, not states (§9.6); Initial and Final are MassTransit's.
        OrderFulfilmentSaga saga = new();

        saga.States
            .Select(s => s.Name)
            .ShouldBe(
                [
                    "Initial",
                    "Final",
                    "AwaitingStock",
                    "AwaitingPayment",
                    "EndingPayment",
                    "AwaitingPrice",
                    "AwaitingConfirmation",
                    "Confirmed",
                    "Compensating"
                ],
                ignoreOrder: true);
    }

    [Fact]
    public void Compensating_writes_out_every_event_it_can_receive()
    {
        // A partition, so a new event fails until classified and a reachable one fails without its branch.
        OrderFulfilmentSaga saga = new();

        string[] reachableHere =
        [
            nameof(saga.StockReleased),
            nameof(saga.PaymentAuthorised),
            nameof(saga.PaymentDeclined),
            nameof(saga.OrderCancelled),
            nameof(saga.StockReserved),
            nameof(saga.StockReservationFailed),

            // AwaitingConfirmation is the door entered with an OrderConfirmed still outstanding.
            nameof(saga.OrderConfirmed),

            // The parcel of that confirmed order, which its carrier took before the cancellation stopped it.
            nameof(saga.ShipmentDispatched),

            // The answers to a price check that was out when the wait ended.
            nameof(saga.OrderPriceHoldExtended),
            nameof(saga.OrderPricesMoved),

            // What a cancellation overtook while the payment was ended or the order priced again, and their timers.
            nameof(saga.PaymentAttemptEnded),
            nameof(saga.OrderPriceProposed),
            nameof(saga.OrderRepriced),
            $"{nameof(saga.PaymentEndTimeout)}.Received",
            $"{nameof(saga.PriceTimeout)}.Received",
            $"{nameof(saga.ReleaseTimeout)}.Received",

            // The exit that ends the payment wait a cancellation from AwaitingPayment leaves armed.
            $"{nameof(saga.PaymentTimeout)}.Received"
        ];

        // OrderPlaced only creates an instance; the others belong to other states.
        string[] notReachableHere =
        [
            nameof(saga.OrderPlaced),
            $"{nameof(saga.StockTimeout)}.Received",
            $"{nameof(saga.ConfirmationTimeout)}.Received",
            $"{nameof(saga.DespatchTimeout)}.Received"
        ];

        string[] declared = DeclaredEvents();

        declared.ShouldNotBeEmpty("the reflection scan found no events on this machine");

        reachableHere
            .Concat(notReachableHere)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ShouldBe(
                declared.OrderBy(n => n, StringComparer.Ordinal),
                "every event this machine declares must be classified as reachable in " +
                "Compensating or not; an event in neither list is one nobody decided about (§9.6).");

        AcceptedIn(saga.Compensating)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ShouldBe(
                reachableHere.OrderBy(n => n, StringComparer.Ordinal),
                "Compensating accepts exactly the events classified as reachable there. A name " +
                "missing from the machine is a branch nobody wrote, which now faults in " +
                "production and is caught by no test here; one the machine has and this list " +
                "does not is a branch nobody argued.");
    }

    [Fact]
    public void The_states_before_Compensating_write_out_what_they_accept()
    {
        // Not a partition: an event with no branch and no entry passes here, which the test below closes.
        OrderFulfilmentSaga saga = new();

        // StockReleased can beat the saga's own OrderCancelled, since Inventory releases on the event (ADR-029).
        Accepts(
            saga.AwaitingStock,
            [
                nameof(saga.StockReserved),
                nameof(saga.StockReservationFailed),
                nameof(saga.OrderCancelled),
                nameof(saga.StockReleased),
                $"{nameof(saga.StockTimeout)}.Received"
            ]);

        Accepts(
            saga.AwaitingPayment,
            [
                nameof(saga.StockReserved),
                nameof(saga.PaymentAuthorised),
                nameof(saga.PaymentDeclined),
                nameof(saga.OrderPriceHoldExtended),
                nameof(saga.OrderPricesMoved),
                nameof(saga.PaymentAttemptEnded),
                nameof(saga.OrderPriceProposed),
                nameof(saga.OrderRepriced),
                nameof(saga.OrderCancelled),
                nameof(saga.StockReleased),
                $"{nameof(saga.PaymentTimeout)}.Received",
                $"{nameof(saga.PaymentEndTimeout)}.Received",
                $"{nameof(saga.PriceTimeout)}.Received"
            ]);

        // The attempt may have been paid before its end was asked for, so both verdicts are accepted here too.
        Accepts(
            saga.EndingPayment,
            [
                nameof(saga.StockReserved),
                nameof(saga.PaymentAuthorised),
                nameof(saga.PaymentDeclined),
                nameof(saga.PaymentAttemptEnded),
                nameof(saga.OrderPriceHoldExtended),
                nameof(saga.OrderPricesMoved),
                nameof(saga.OrderPriceProposed),
                nameof(saga.OrderRepriced),
                nameof(saga.OrderCancelled),
                nameof(saga.StockReleased),
                $"{nameof(saga.PaymentTimeout)}.Received",
                $"{nameof(saga.PaymentEndTimeout)}.Received",
                $"{nameof(saga.PriceTimeout)}.Received"
            ]);

        // No verdict: nothing is being paid, and one that lands is money nobody can account for.
        Accepts(
            saga.AwaitingPrice,
            [
                nameof(saga.StockReserved),
                nameof(saga.PaymentAttemptEnded),
                nameof(saga.OrderPriceHoldExtended),
                nameof(saga.OrderPricesMoved),
                nameof(saga.OrderPriceProposed),
                nameof(saga.OrderRepriced),
                nameof(saga.OrderCancelled),
                nameof(saga.StockReleased),
                $"{nameof(saga.PaymentTimeout)}.Received",
                $"{nameof(saga.PaymentEndTimeout)}.Received",
                $"{nameof(saga.PriceTimeout)}.Received"
            ]);

        // A despatch can beat the acknowledgement, since §9.4 orders nothing between OrderConfirmed's consumers.
        Accepts(
            saga.AwaitingConfirmation,
            [
                nameof(saga.StockReserved),
                nameof(saga.OrderConfirmed),
                nameof(saga.OrderCancelled),
                nameof(saga.ShipmentDispatched),
                nameof(saga.StockReleased),
                nameof(saga.OrderPriceHoldExtended),
                nameof(saga.OrderPricesMoved),
                nameof(saga.PaymentAttemptEnded),
                nameof(saga.OrderPriceProposed),
                nameof(saga.OrderRepriced),
                $"{nameof(saga.ConfirmationTimeout)}.Received"
            ]);

        // A second OrderConfirmed here is a duplicate, and StockReleased is Inventory acting on the event alone.
        Accepts(
            saga.Confirmed,
            [
                nameof(saga.StockReserved),
                nameof(saga.OrderConfirmed),
                nameof(saga.OrderCancelled),
                nameof(saga.ShipmentDispatched),
                nameof(saga.StockReleased),
                nameof(saga.OrderPriceHoldExtended),
                nameof(saga.OrderPricesMoved),
                nameof(saga.PaymentAttemptEnded),
                nameof(saga.OrderPriceProposed),
                nameof(saga.OrderRepriced),
                $"{nameof(saga.DespatchTimeout)}.Received"
            ]);
    }

    [Fact]
    public void Every_declared_event_is_handled_in_some_state()
    {
        string[] declared = DeclaredEvents();
        declared.ShouldNotBeEmpty("the reflection scan found no events on this machine");

        string[] handled = [.. FulfilmentHappenings.Accepted().Select(pair => pair.Event).Distinct()];

        declared
            .Except(handled)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ShouldBeEmpty(
                "every event this machine declares must be receivable in at least one state. " +
                "One that is receivable nowhere is a binding on the saga's queue with no " +
                "transition behind it, which faults on every delivery and reaches the error " +
                "queue once §9.8's five retries are spent.");
    }

    [Fact]
    public void The_machine_hands_every_declared_event_to_the_decisions_in_every_state()
    {
        // An event bound in one state and forgotten in another would be refused with nobody having decided it.
        OrderFulfilmentSaga saga = new();
        string[] declared = DeclaredEvents();
        declared.ShouldBe(FulfilmentHappenings.All.Keys, ignoreOrder: true);

        BoundIn(saga, saga.Initial).ShouldBe([nameof(saga.OrderPlaced)]);

        foreach (State state in saga.States.Where(s => s.Name is not ("Initial" or "Final")))
            BoundIn(saga, state).ShouldBe(declared, ignoreOrder: true, state.Name);
    }

    [Fact]
    public void The_machines_states_are_the_decisions_stages() =>
        // By name, which is what the row stores and the adapter parses.
        new OrderFulfilmentSaga()
            .States
            .Select(s => s.Name)
            .Where(n => n is not "Final")
            .ShouldBe(Enum.GetNames<FulfilmentStage>(), ignoreOrder: true);

    // .AnyReceived is MassTransit's own, accepted in every state to drop a stale timer.
    private static IEnumerable<string> BoundIn(OrderFulfilmentSaga saga, State state) =>
        saga
            .NextEvents(state)
            .Select(e => e.Name)
            .Where(n => !n.EndsWith(".AnyReceived", StringComparison.Ordinal));

    private static IEnumerable<string> AcceptedIn(State state) =>
        FulfilmentHappenings.Accepted().Where(pair => pair.State == state.Name).Select(pair => pair.Event);

    /// <summary>Every declared event, a <see cref="Schedule{TInstance, TMessage}"/> as its <c>.Received</c>.</summary>
    private static string[] DeclaredEvents() =>
    [
        .. typeof(OrderFulfilmentSaga)
            .GetProperties()
            .Where(pi => typeof(Event).IsAssignableFrom(pi.PropertyType))
            .Select(pi => pi.Name),
        .. typeof(OrderFulfilmentSaga)
            .GetProperties()
            .Where(pi => pi.PropertyType.IsGenericType &&
                pi.PropertyType.GetGenericTypeDefinition() == typeof(Schedule<,>))
            .Select(pi => $"{pi.Name}.Received")
    ];

    private static void Accepts(State state, string[] expected) =>
        AcceptedIn(state)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ShouldBe(
                expected.OrderBy(n => n, StringComparer.Ordinal),
                $"{state.Name} accepts exactly the events written out for it. One the machine " +
                "has and this list does not is a branch nobody argued; one this list has and " +
                "the machine does not is an arrival that faults to the error queue.");

    [Fact]
    public void Every_wait_state_declares_a_schedule()
    {
        // Structural, because a wait whose schedule is deleted has no behavioural test left to go red.
        OrderFulfilmentSaga saga = new();

        object?[] schedules =
        [
            saga.StockTimeout,
            saga.PaymentTimeout,
            saga.PaymentEndTimeout,
            saga.PriceTimeout,
            saga.ConfirmationTimeout,
            saga.DespatchTimeout,
            saga.ReleaseTimeout
        ];

        schedules.ShouldAllBe(s => s != null);

        // Equality, so a wait state without a schedule fails and so does a schedule left behind.
        schedules.Length.ShouldBe(saga.States.Count(s => s.Name is not ("Initial" or "Final")));
    }
}
