// Removed with: Inventory, Notifications, Ordering, Payments, Privacy, Receipts, Shipping
using System.Reflection;
using MassTransit;
using Ordering.Application.Tests;
using Ordering.Infrastructure.Messaging;
using Shouldly;
using Xunit;

namespace Platform.IntegrationTests.Journey;

/// <summary>Every transition the order saga declares is driven by a journey or held by a named suite (§12.1).</summary>
/// <remarks>
/// Read off the machine, so a new <c>During</c> block fails until classified. The undrivable ones are arrivals
/// the broker orders (§12.5).
/// </remarks>
public sealed class SagaCoverageTests
{
    private const BindingFlags OwnPublicMethods =
        BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private static readonly Assembly Journeys = typeof(SagaCoverageTests).Assembly;

    private static readonly Assembly InMemorySuite = typeof(CoversAttribute).Assembly;

    /// <summary>MassTransit's own event on every schedule, which only discards a message from a stale token.</summary>
    private const string AnyReceivedSuffix = ".AnyReceived";

    /// <summary>The lifecycle event <c>BeforeEnterAny</c> binds to stamp <c>StateEnteredAt</c>; nothing
    /// arrives.</summary>
    private const string BeforeEnterSuffix = ".BeforeEnter";

    /// <summary>Transitions an arrival race or a duplicate causes, each claimed by an in-memory suite's test.</summary>
    private static readonly HashSet<(string State, string Event)> InMemory =
    [
        // Inventory's release beating the saga's own OrderCancelled (§9.6): the broker orders two publishers.
        ("AwaitingStock", "StockReleased"),
        ("AwaitingPayment", "StockReleased"),
        ("AwaitingConfirmation", "StockReleased"),
        ("Confirmed", "StockReleased"),

        // A state that lasts the length of one message: the saga leaves AwaitingConfirmation on the next event.
        ("AwaitingConfirmation", "OrderCancelled"),

        // Shipping beating Ordering's own acknowledgement (§3.2), which needs the broker to reorder two services.
        ("AwaitingConfirmation", "ShipmentDispatched"),

        // The carrier taking the parcel before the cancellation reaches Shipping, which the broker orders.
        ("Compensating", "ShipmentDispatched"),

        // Redeliveries the inbox filter would swallow in a running system (§9.5), delivered to the machine alone.
        ("Confirmed", "OrderConfirmed"),
        ("Compensating", "OrderConfirmed"),

        // Inventory's answer to a ReserveStock delivered twice, which takes a crash between its work and its inbox row.
        ("AwaitingPayment", "StockReserved"),
        ("EndingPayment", "StockReserved"),
        ("AwaitingPrice", "StockReserved"),
        ("AwaitingConfirmation", "StockReserved"),
        ("Confirmed", "StockReserved"),

        // The order's answer about its price, late because the payment was decided while the prices were compared.
        ("AwaitingConfirmation", "OrderPriceHoldExtended"),
        ("AwaitingConfirmation", "OrderPricesMoved"),
        ("Confirmed", "OrderPriceHoldExtended"),
        ("Confirmed", "OrderPricesMoved"),
        ("Compensating", "OrderPriceHoldExtended"),
        ("Compensating", "OrderPricesMoved"),

        // An answer about a price or an attempt the saga is past, which the inbox filter or the token stops in a
        // running system.
        ("AwaitingPayment", "PaymentAttemptEnded"),
        ("AwaitingPayment", "OrderPriceProposed"),
        ("AwaitingPayment", "OrderRepriced"),
        ("AwaitingConfirmation", "PaymentAttemptEnded"),
        ("AwaitingConfirmation", "OrderPriceProposed"),
        ("AwaitingConfirmation", "OrderRepriced"),
        ("Confirmed", "PaymentAttemptEnded"),
        ("Confirmed", "OrderPriceProposed"),
        ("Confirmed", "OrderRepriced"),
        ("EndingPayment", "OrderPriceHoldExtended"),
        ("EndingPayment", "OrderPricesMoved"),
        ("EndingPayment", "OrderPriceProposed"),
        ("EndingPayment", "OrderRepriced"),
        ("AwaitingPrice", "PaymentAttemptEnded"),
        ("AwaitingPrice", "OrderPriceHoldExtended"),
        ("AwaitingPrice", "OrderPricesMoved"),
        ("Compensating", "OrderPriceProposed"),
        ("Compensating", "OrderRepriced"),

        // A decline crossing the end of its attempt, which one lock in Payments orders (ADR-413).
        ("EndingPayment", "PaymentDeclined"),

        // Inventory's release beating the cancellation, in the two states a new price adds.
        ("EndingPayment", "StockReleased"),
        ("AwaitingPrice", "StockReleased"),

        // Each wait's timer arriving after the saga left that wait: the scheduler recalls nothing (ADR-021).
        ("AwaitingPayment", "PaymentEndTimeout.Received"),
        ("AwaitingPayment", "PriceTimeout.Received"),
        ("EndingPayment", "PaymentTimeout.Received"),
        ("EndingPayment", "PriceTimeout.Received"),
        ("AwaitingPrice", "PaymentTimeout.Received"),
        ("AwaitingPrice", "PaymentEndTimeout.Received"),
        ("Compensating", "PaymentEndTimeout.Received"),
        ("Compensating", "PriceTimeout.Received"),

        // The second expiry of a wait that was armed twice: the first lapsing is driven, a second would be a clock.
        ("Compensating", "PaymentTimeout.Received")
    ];

    [Fact]
    public void Every_transition_the_saga_declares_is_driven_by_a_journey_or_held_by_a_named_suite()
    {
        HashSet<(string State, string Event)> declared = Declared();
        Dictionary<(string State, string Event), List<string>> driven = Claimed(Journeys);

        foreach ((string State, string Event) pair in declared)
        {
            bool journey = driven.ContainsKey(pair);
            bool memory = InMemory.Contains(pair);

            (journey || memory).ShouldBeTrue(
                $"{pair.State} / {pair.Event} is declared by the saga and no journey covers it and no suite holds it");
            (journey && memory).ShouldBeFalse(
                $"{pair.State} / {pair.Event} is both driven by a journey and listed as one that cannot be");
        }
    }

    [Fact]
    public void Nothing_is_claimed_for_a_transition_the_saga_does_not_declare()
    {
        HashSet<(string State, string Event)> declared = Declared();

        foreach ((string State, string Event) pair in Claimed(Journeys).Keys.Concat(InMemory))
        {
            declared.ShouldContain(pair, $"{pair.State} / {pair.Event} is claimed and the saga has no such transition");
        }
    }

    [Fact]
    public void The_in_memory_suite_claims_exactly_the_transitions_listed_as_held_there()
    {
        // By attribute, as a journey's are, so a name in a comment or an unused line claims nothing.
        Claimed(InMemorySuite).Keys.ShouldBe(InMemory, ignoreOrder: true);
    }

    [Fact]
    public void Every_method_that_claims_a_transition_is_a_test()
    {
        foreach (MethodInfo method in CoveringMethods(Journeys).Concat(CoveringMethods(InMemorySuite)))
            method.GetCustomAttribute<FactAttribute>().ShouldNotBeNull($"{method.DeclaringType!.Name}.{method.Name}");
    }

    private static HashSet<(string State, string Event)> Declared()
    {
        OrderFulfilmentSaga saga = new();
        HashSet<(string State, string Event)> declared = [];

        foreach (State state in saga.States)
        {
            foreach (Event @event in saga.NextEvents(state))
            {
                if (!@event.Name.EndsWith(AnyReceivedSuffix, StringComparison.Ordinal) &&
                    !@event.Name.EndsWith(BeforeEnterSuffix, StringComparison.Ordinal))
                    declared.Add((state.Name, @event.Name));
            }
        }

        // A machine read as empty would hold every claim to nothing, which every claim passes.
        declared.Count.ShouldBeGreaterThan(20);

        return declared;
    }

    private static Dictionary<(string State, string Event), List<string>> Claimed(Assembly suite)
    {
        Dictionary<(string State, string Event), List<string>> driven = [];

        foreach (MethodInfo method in CoveringMethods(suite))
        {
            foreach (CoversAttribute covers in method.GetCustomAttributes<CoversAttribute>())
            {
                (string, string) pair = (covers.State, covers.Event);
                if (!driven.TryGetValue(pair, out List<string>? by))
                    driven[pair] = by = [];

                by.Add($"{method.DeclaringType!.Name}.{method.Name}");
            }
        }

        return driven;
    }

    private static IEnumerable<MethodInfo> CoveringMethods(Assembly suite) =>
        suite
            .GetTypes()
            .SelectMany(type => type.GetMethods(OwnPublicMethods))
            .Where(method => method.GetCustomAttributes<CoversAttribute>().Any());
}
