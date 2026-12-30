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
[Collection(nameof(OrderFulfilmentSagaCollection))]
public sealed class OrderFulfilmentSagaOrdersOfEventsTests
{
    /// <summary>What the whole search may take on CI's runner.</summary>
    private const int SearchLimit = 120_000;

    private const string Unshipped = "the parcel left and its order can still be cancelled";

    private const string UntoldDespatch = "the parcel of a cancelled order left and nobody is told";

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

    [Fact(Timeout = SearchLimit)]
    public async Task No_order_of_events_loses_an_order_in_silence()
    {
        SagaExploration found = await ExploreAsync(
            new OrderFulfilmentSurroundings(),
            new SagaSearch(),
            TestContext.Current.CancellationToken);
        TestContext.Current.TestOutputHelper?.WriteLine(found.ToString());

        found.ShouldFindOnly();
    }

    [Fact(Timeout = SearchLimit)]
    public async Task A_despatch_discarded_with_no_instance_is_found_and_MassTransit_replays_it()
    {
        SagaExploration found = await ExploreAsync(
            new OrderFulfilmentSurroundings(),
            new SagaSearch { DiscardedWithNoInstance = [typeof(ShipmentDispatched)] },
            TestContext.Current.CancellationToken);

        found.ShouldFindOnly(Unshipped, UntoldDespatch);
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

        found.ShouldFindOnly(UntoldDespatch);
        await ShouldReplayAsync(found.Losses.ShouldHaveSingleItem().Steps, TestContext.Current.CancellationToken);
    }

    private static bool IsUntold(SagaEnding<OrderFulfilmentWorld> end) =>
        !end.World.IsReviewed && end.Faulted.Count == 0;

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
            ct);

    private static async Task ShouldReplayAsync(IReadOnlyList<SagaStep> steps, CancellationToken ct)
    {
        (ServiceProvider provider, ITestHarness harness) = await OrderFulfilmentSagaHarness.StartHarnessAsync();
        await using ServiceProvider _ = provider;

        IReadOnlyList<object> sent = await SagaReplay.RunAsync(harness, steps, ct);

        string[] expected = [.. steps.SelectMany(step => step.Sent).Select(message => message.GetType().Name)];
        expected.ShouldNotBeEmpty();
        sent.Select(message => message.GetType().Name).ShouldBe(expected);
    }
}
