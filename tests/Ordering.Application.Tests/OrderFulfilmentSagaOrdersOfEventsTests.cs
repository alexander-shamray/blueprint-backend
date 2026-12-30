using Common.Contracts.Inventory.V1;
using Common.Contracts.Inventory.V2;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Shipping.V1;
using Common.TestSupport;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Messaging;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>§9.6's saga through every sequence in which an order's messages and timers may arrive.</summary>
/// <remarks>The search has no clock, so a fault that only makes an order wait for one of §9.6's timers is not
/// noticed.</remarks>
[Collection(nameof(OrderFulfilmentSagaCollection))]
public sealed class OrderFulfilmentSagaOrdersOfEventsTests
{
    /// <summary>What the whole search may take on CI's runner.</summary>
    private const int SearchLimit = 120_000;

    private const string Unshipped = "the parcel left and its order can still be cancelled";

    private const string UntoldDespatch = "the parcel of a cancelled order left and nobody is told";

    private const string UnheardPayment = "a payment reaches the saga and nobody hears of it";

    private const string Refusal = "the saga refuses a message it was never given before";

    /// <summary>A known gap: Compensating has no branch for a despatch, so the parcel of an order cancelled before
    /// its confirmation arrived ends in the error queue.</summary>
    private const string RefusedDespatch = "the saga refuses a despatch (#3258)";

    private static readonly SagaLossRule<OrderFulfilmentWorld>[] Rules =
    [
        new(Unshipped, end => end.World is { Parcel: Parcel.Gone, Order: OrderStatus.Packed }),
        new(
            UntoldDespatch,
            end => end.World is { Parcel: Parcel.Gone, Order: OrderStatus.Cancelled } && IsUntold(end)),
        new(
            "an order is left open and nobody is told",
            end => end.World.Order is not (OrderStatus.Cancelled or OrderStatus.Shipped) && IsUntold(end)),
        new("the saga waits for ever", end => end.HasInstance),
        new("a command waits for ever", end => end.Stuck.Count > 0)
    ];

    private static readonly SagaDeliveryRule[] DeliveryRules =
    [
        new(UnheardPayment, taking => taking is { Message: PaymentAuthorised, Fault: null, Sent.Count: 0 }),
        new(RefusedDespatch, taking => taking.Message is ShipmentDispatched && IsRefusal(taking)),
        new(Refusal, taking => taking.Message is not ShipmentDispatched && IsRefusal(taking)),
        new(
            "an order is cancelled for no reason",
            taking => taking.Sent.OfType<CancelOrder>().Any(cancel => string.IsNullOrEmpty(cancel.Reason)))
    ];

    /// <summary>Every way an order comes to rest on main. One more or one fewer is a change of the workflow, which
    /// whoever makes it reads here.</summary>
    private static readonly OrderFulfilmentWorld[] Endings =
    [
        Shipped(ReviewRows.None),
        Shipped(ReviewRows.NotConfirmed),
        Shipped(ReviewRows.NotDespatched),
        Packed(ReviewRows.NotConfirmed),
        Packed(ReviewRows.NotDespatched),
        Cancelled(StockHold.Refused, Parcel.Voided, ReviewRows.None),
        Cancelled(StockHold.Refused, Parcel.Voided, ReviewRows.StockNotReleased),
        Cancelled(StockHold.Released, Parcel.Voided, ReviewRows.None),
        Cancelled(StockHold.Released, Parcel.Voided, ReviewRows.PaymentAuthorised),
        Cancelled(StockHold.Released, Parcel.Voided, ReviewRows.PaymentAuthorised | ReviewRows.StockNotReleased),
        Cancelled(StockHold.Released, Parcel.Voided, ReviewRows.CancelledAfterConfirmation),
        Cancelled(
            StockHold.Released,
            Parcel.Voided,
            ReviewRows.CancelledAfterConfirmation | ReviewRows.NotDespatched),
        Cancelled(
            StockHold.Released,
            Parcel.Voided,
            ReviewRows.CancelledAfterConfirmation | ReviewRows.StockNotReleased),
        Cancelled(StockHold.Released, Parcel.Voided, ReviewRows.NotConfirmed),
        Cancelled(StockHold.Released, Parcel.Voided, ReviewRows.NotDespatched),
        Cancelled(StockHold.Released, Parcel.Voided, ReviewRows.StockNotReleased),
        // Told by the error queue alone, which is RefusedDespatch.
        Cancelled(StockHold.Released, Parcel.Gone, ReviewRows.None),
        Cancelled(StockHold.Released, Parcel.Gone, ReviewRows.StockNotReleased),
        Cancelled(StockHold.Released, Parcel.Gone, ReviewRows.CancelledAfterConfirmation),
        Cancelled(
            StockHold.Released,
            Parcel.Gone,
            ReviewRows.CancelledAfterConfirmation | ReviewRows.NotConfirmed),
        Cancelled(
            StockHold.Released,
            Parcel.Gone,
            ReviewRows.CancelledAfterConfirmation | ReviewRows.NotDespatched),
        Cancelled(
            StockHold.Released,
            Parcel.Gone,
            ReviewRows.CancelledAfterConfirmation | ReviewRows.StockNotReleased)
    ];

    [Fact(Timeout = SearchLimit)]
    public async Task No_order_of_events_loses_an_order_in_silence()
    {
        SagaExploration found = await ExploreAsync(
            new OrderFulfilmentSurroundings(),
            new SagaSearch(),
            TestContext.Current.CancellationToken);
        TestContext.Current.TestOutputHelper?.WriteLine(found.ToString());

        found.ShouldFindOnly(RefusedDespatch);
        found.Endings.ShouldBe(Endings.Select(ending => $"{ending}"), ignoreOrder: true);
    }

    [Fact(Timeout = SearchLimit)]
    public async Task No_order_of_events_loses_an_order_when_the_saga_takes_one_of_them_twice()
    {
        SagaExploration found = await ExploreAsync(
            new OrderFulfilmentSurroundings(),
            new SagaSearch { Duplicates = 1 },
            TestContext.Current.CancellationToken);
        TestContext.Current.TestOutputHelper?.WriteLine(found.ToString());

        found.ShouldFindOnly(RefusedDespatch);
    }

    [Fact(Timeout = SearchLimit)]
    public async Task The_despatch_a_compensating_saga_refuses_is_refused_by_MassTransit_too()
    {
        SagaExploration found = await ExploreAsync(
            new OrderFulfilmentSurroundings(),
            new SagaSearch(),
            TestContext.Current.CancellationToken);
        SagaLoss loss = found.Losses.ShouldHaveSingleItem();
        loss.Steps[^1].Received.ShouldBeOfType<ShipmentDispatched>();

        await ShouldReplayAsync(
            loss.Steps,
            TestContext.Current.CancellationToken,
            harness => OrderFulfilmentSagaHarness
                .ConsumeFaults<ShipmentDispatched>(harness)
                .ShouldHaveSingleItem()
                .ShouldNotBeNull());
    }

    [Fact(Timeout = SearchLimit)]
    public async Task An_authorisation_that_outlives_the_saga_is_found_when_124_is_put_back()
    {
        SagaExploration found = await ExploreAsync(
            new OrderFulfilmentSurroundings(),
            new SagaSearch
            {
                Planted = new()
                {
                    Unrecorded = [nameof(OrderFulfilmentState.PaymentVerdictOutstanding)],
                    DiscardedWithNoInstance = [typeof(PaymentAuthorised)]
                }
            },
            TestContext.Current.CancellationToken);

        found.ShouldFindOnly(UnheardPayment, RefusedDespatch);
        SagaLoss loss = found.Losses.Single(l => l.Rule == UnheardPayment);
        loss.Steps[^1].Received.ShouldBeOfType<PaymentAuthorised>();
        await ShouldReplayAsync([.. loss.Steps.SkipLast(1)], TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = SearchLimit)]
    public async Task A_release_that_overtakes_its_cancellation_is_found_when_129_is_put_back()
    {
        SagaExploration found = await ExploreAsync(
            new OrderFulfilmentSurroundings(),
            new SagaSearch
            {
                Planted = new()
                {
                    Unhandled =
                    [
                        new(nameof(OrderFulfilmentSaga.AwaitingStock), typeof(StockReleased)),
                        new(nameof(OrderFulfilmentSaga.AwaitingPayment), typeof(StockReleased))
                    ]
                }
            },
            TestContext.Current.CancellationToken);

        found.ShouldFindOnly(Refusal, RefusedDespatch);
        SagaLoss loss = found.Losses.Single(l => l.Rule == Refusal);
        loss.Steps[^1].Received.ShouldBeOfType<StockReleased>();
        await ShouldReplayAsync([.. loss.Steps.SkipLast(1)], TestContext.Current.CancellationToken);
    }

    [Theory(Timeout = SearchLimit)]
    [InlineData(nameof(OrderFulfilmentState.CancellationObserved))]
    [InlineData(nameof(OrderFulfilmentState.StockReleaseSettled))]
    [InlineData(nameof(OrderFulfilmentState.CancelReason))]
    public async Task A_fact_the_saga_no_longer_records_is_noticed(string property) =>
        (await IsNoticedAsync(new SagaFaults { Unrecorded = [property] }, TestContext.Current.CancellationToken))
            .ShouldBeTrue();

    [Theory(Timeout = SearchLimit)]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingStock), typeof(StockReserved))]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingStock), typeof(StockReservationExpired))]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingStock), typeof(OrderCancelled))]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingPayment), typeof(PaymentAuthorised))]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingPayment), typeof(PaymentAuthorisationExpired))]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingConfirmation), typeof(OrderConfirmed))]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingConfirmation), typeof(OrderCancelled))]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingConfirmation), typeof(ConfirmationExpired))]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingConfirmation), typeof(ShipmentDispatched))]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingConfirmation), typeof(StockReleased))]
    [InlineData(nameof(OrderFulfilmentSaga.Confirmed), typeof(ShipmentDispatched))]
    [InlineData(nameof(OrderFulfilmentSaga.Confirmed), typeof(DespatchExpired))]
    [InlineData(nameof(OrderFulfilmentSaga.Compensating), typeof(StockReleased))]
    [InlineData(nameof(OrderFulfilmentSaga.Compensating), typeof(StockReleaseExpired))]
    [InlineData(nameof(OrderFulfilmentSaga.Compensating), typeof(PaymentAuthorised))]
    [InlineData(nameof(OrderFulfilmentSaga.Compensating), typeof(OrderConfirmed))]
    public async Task A_branch_turned_into_an_ignore_is_noticed(string state, Type message) =>
        (await IsNoticedAsync(
            new SagaFaults { Ignored = [new(state, message)] },
            TestContext.Current.CancellationToken)).ShouldBeTrue();

    // What the search does not see, so nobody takes a green run for more than it says: a timer or a later message
    // brings each of these orders to an ending it could have had anyway.
    [Theory(Timeout = SearchLimit)]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingStock), typeof(StockReservationFailed))]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingStock), typeof(StockReleased))]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingPayment), typeof(PaymentDeclined))]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingPayment), typeof(OrderCancelled))]
    [InlineData(nameof(OrderFulfilmentSaga.AwaitingPayment), typeof(StockReleased))]
    [InlineData(nameof(OrderFulfilmentSaga.Confirmed), typeof(OrderCancelled))]
    [InlineData(nameof(OrderFulfilmentSaga.Confirmed), typeof(StockReleased))]
    [InlineData(nameof(OrderFulfilmentSaga.Compensating), typeof(PaymentDeclined))]
    public async Task A_branch_whose_loss_only_delays_an_order_is_left_to_the_sagas_own_tests(
        string state,
        Type message) =>
        (await IsNoticedAsync(
            new SagaFaults { Ignored = [new(state, message)] },
            TestContext.Current.CancellationToken)).ShouldBeFalse();

    [Fact(Timeout = SearchLimit)]
    public async Task A_despatch_discarded_with_no_instance_is_found_and_MassTransit_replays_it()
    {
        SagaExploration found = await ExploreAsync(
            new OrderFulfilmentSurroundings(),
            new SagaSearch { Planted = new() { DiscardedWithNoInstance = [typeof(ShipmentDispatched)] } },
            TestContext.Current.CancellationToken);

        found.ShouldFindOnly(Unshipped, UntoldDespatch, RefusedDespatch);
        SagaLoss loss = found.Losses.Single(l => l.Rule == Unshipped);
        // The last of them is the discard this test asked for, which the real saga answers with MarkOrderShipped.
        SagaStep[] taken = [.. loss.Steps.Where(step => step.ToSaga)];
        taken[^1].Received.ShouldBeOfType<ShipmentDispatched>();
        await ShouldReplayAsync(taken[..^1], TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = SearchLimit)]
    public async Task A_despatch_of_a_cancelled_order_that_raises_no_review_is_found_and_MassTransit_replays_it()
    {
        SagaExploration found = await ExploreAsync(
            new OrderFulfilmentSurroundings { ReviewsDespatchOfCancelled = false },
            new SagaSearch(),
            TestContext.Current.CancellationToken);

        found.ShouldFindOnly(UntoldDespatch, RefusedDespatch);
        await ShouldReplayAsync(
            found.Losses.Single(loss => loss.Rule == UntoldDespatch).Steps,
            TestContext.Current.CancellationToken);
    }

    // Without the branch an instance waits for ever on a verdict that never comes, and here one always does.
    [Fact(Timeout = SearchLimit)]
    public async Task A_wait_for_Payments_with_no_end_is_not_noticed_as_the_modelled_Payments_always_answers() =>
        (await IsNoticedAsync(
            new SagaFaults
            {
                Ignored = [new(nameof(OrderFulfilmentSaga.Compensating), typeof(PaymentAuthorisationExpired))]
            },
            TestContext.Current.CancellationToken)).ShouldBeFalse();

    private static bool IsUntold(SagaEnding<OrderFulfilmentWorld> end) =>
        !end.World.IsReviewed && end.Faulted.Count == 0;

    // With no instance a fault is the saga's own answer (§9.6), and so may a repeat's be: the inbox drops it first.
    private static bool IsRefusal(SagaTaking taking) =>
        taking is { HadInstance: true, IsRepeat: false, Fault: not null };

    private static OrderFulfilmentWorld Shipped(ReviewRows reviews) =>
        new(OrderStatus.Shipped, StockHold.Held, PaymentHold.Authorised, Parcel.Gone, reviews);

    private static OrderFulfilmentWorld Packed(ReviewRows reviews) =>
        new(OrderStatus.Packed, StockHold.Held, PaymentHold.Authorised, Parcel.Booked, reviews);

    private static OrderFulfilmentWorld Cancelled(StockHold stock, Parcel parcel, ReviewRows reviews) =>
        new(OrderStatus.Cancelled, stock, PaymentHold.Ended, parcel, reviews);

    /// <summary>Whether the test of main would fail with these faults in the saga.</summary>
    private static async Task<bool> IsNoticedAsync(SagaFaults planted, CancellationToken ct)
    {
        SagaExploration found = await ExploreAsync(
            new OrderFulfilmentSurroundings(),
            new SagaSearch { Planted = planted },
            TestContext.Current.CancellationToken);
        TestContext.Current.TestOutputHelper?.WriteLine(found.ToString());
        found.IsComplete.ShouldBeTrue();

        return found.Losses is not [{ Rule: RefusedDespatch }] ||
            !found.Endings.SetEquals(Endings.Select(ending => $"{ending}"));
    }

    private static Task<SagaExploration> ExploreAsync(
        OrderFulfilmentSurroundings surroundings,
        SagaSearch search,
        CancellationToken ct) =>
        SagaExplorer.ExploreAsync(
            new OrderFulfilmentSaga(
                Options.Create(new OrderFulfilmentTimeouts()),
                new OrderFulfilmentSagaHarness.SteppedClock(SagaContracts.Occurred)),
            surroundings,
            Rules,
            search,
            DeliveryRules,
            ct);

    private static async Task ShouldReplayAsync(
        IReadOnlyList<SagaStep> steps,
        CancellationToken ct,
        Action<ITestHarness>? alsoShould = null)
    {
        (ServiceProvider provider, ITestHarness harness) = await OrderFulfilmentSagaHarness.StartHarnessAsync();
        await using ServiceProvider _ = provider;

        IReadOnlyList<object> sent = await SagaReplay.RunAsync(harness, steps, ct);

        string[] expected = [.. steps.SelectMany(step => step.Sent).Select(message => message.GetType().Name)];
        expected.ShouldNotBeEmpty();
        sent.Select(message => message.GetType().Name).ShouldBe(expected);
        alsoShould?.Invoke(harness);
    }
}
