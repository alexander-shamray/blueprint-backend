using System.Net;
using Common.Application;
using Common.Contracts;
using Common.Contracts.Inventory.V2;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Shipping.V1;
using Inventory.TestSupport;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
// Aliased because Common.Application has a DependencyInjection too.
using MessagingRegistration = Inventory.Infrastructure.Messaging.DependencyInjection;

namespace Inventory.Api.Tests;

/// <summary>The events §3.2 has Inventory consume, over the real broker Ordering and Shipping publish into.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class InventoryEventEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_cancellation_releases_the_reservation_and_publishes_StockReleased()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));
        await EventuallyStatus(order, "Reserved");

        await PublishAsync(OrderCancelledFor(order));

        await EventuallyStatus(order, "Released");
        (await Available(product)).ShouldBe(3);
        (await fixture.OutboxAsync())
            .Count(r => r.MessageType.Contains("StockReleased", StringComparison.Ordinal) &&
                r.Lane == OutboxLane.Broker)
            .ShouldBe(1);
    }

    [Fact]
    public async Task A_cancellation_for_an_unknown_order_writes_the_tombstone_and_still_publishes()
    {
        var order = Guid.CreateVersion7();

        await PublishAsync(OrderCancelledFor(order));

        await EventuallyStatus(order, "Released");
        (await fixture.OutboxAsync())
            .Count(r => r.MessageType.Contains("StockReleased", StringComparison.Ordinal) &&
                r.Lane == OutboxLane.Broker)
            .ShouldBe(1);
    }

    [Fact]
    public async Task A_despatch_fulfils_the_reservation_moves_reserved_and_publishes_nothing()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));
        await EventuallyStatus(order, "Reserved");
        int staged = (await fixture.OutboxAsync()).Count;

        await PublishAsync(ShipmentDispatchedFor(order));

        await EventuallyStatus(order, "Fulfilled");
        (await Available(product)).ShouldBe(1);
        (await StockRows.CommittedAsync(fixture, product))
            .ShouldBe(0);
        (await fixture.OutboxAsync()).Count.ShouldBe(staged, "no §3.2 event describes despatch");
    }

    [Fact]
    public async Task A_release_after_despatch_publishes_the_postcondition_and_returns_nothing()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));
        await EventuallyStatus(order, "Reserved");
        await PublishAsync(ShipmentDispatchedFor(order));
        await EventuallyStatus(order, "Fulfilled");

        await PublishAsync(OrderCancelledFor(order));

        await Eventually(
            async () => (await fixture.OutboxAsync())
                .Count(r => r.MessageType.Contains("StockReleased", StringComparison.Ordinal) &&
                    r.Lane == OutboxLane.Broker),
            expected: 1,
            because: "ADR-024's first guarantee holds after despatch too");
        (await StatusAsync(order)).ShouldBe("Fulfilled");
        (await Available(product)).ShouldBe(1, "the stock left; nothing comes back");
    }

    [Fact]
    public async Task A_despatch_against_a_released_reservation_moves_nothing_and_is_recorded()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));
        await EventuallyStatus(order, "Reserved");
        await PublishAsync(OrderCancelledFor(order));
        await EventuallyStatus(order, "Released");

        await PublishAsync(ShipmentDispatchedFor(order));

        await Eventually(
            () => fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM inventory.Reservations
                WHERE OrderId = {0}
                    AND DespatchedUnreservedAt IS NOT NULL
                """,
                order),
            expected: 1,
            because: "the open case is recorded as state, not logged and forgotten");
        (await Available(product)).ShouldBe(3, "ADR-029's gap is left open, visibly");
        (await fixture.OutboxAsync()).ShouldContain(
            r => r.MessageType.Contains("DespatchedUnreservedDomainEvent", StringComparison.Ordinal) &&
                r.Lane == OutboxLane.Local);

        HttpResponseMessage reinstate =
            await ReservationTestSupport.ReinstateAsync(Admin(), order, Guid.CreateVersion7());
        reinstate.StatusCode.ShouldBe(
            HttpStatusCode.UnprocessableEntity,
            "the parcel has gone; there is nothing to reinstate");
        (await Available(product)).ShouldBe(3, "and no stock was re-taken for a shipped order");
    }

    [Fact]
    public async Task A_despatch_for_an_unknown_order_holds_nothing_and_is_recorded()
    {
        var order = Guid.CreateVersion7();
        int staged = (await fixture.OutboxAsync()).Count;
        ShipmentDispatched despatch = ShipmentDispatchedFor(order);

        await PublishAsync(despatch);

        (await fixture.InboxAsync(despatch.MessageId)).ShouldHaveSingleItem();
        (await fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM inventory.Reservations WHERE OrderId = {0}",
                order))
            .ShouldBe(0, "a despatch for an order this service never reserved holds nothing");
        (await fixture.OutboxAsync()).Count.ShouldBe(staged, "no §3.2 event describes despatch");
    }

    [Fact]
    public async Task A_despatch_against_the_tombstone_moves_nothing()
    {
        var order = Guid.CreateVersion7();
        await PublishAsync(OrderCancelledFor(order));
        await EventuallyStatus(order, "Released");

        await PublishAsync(ShipmentDispatchedFor(order));

        (await StatusAsync(order)).ShouldBe("Released");
        (await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM inventory.Reservations
                WHERE OrderId = {0}
                    AND DespatchedUnreservedAt IS NULL
                """,
                order))
            .ShouldBe(1, "a tombstone never held stock, so despatch records nothing on it");
        (await fixture.OutboxAsync()).ShouldNotContain(
            r => r.MessageType.Contains("DespatchedUnreservedDomainEvent", StringComparison.Ordinal) &&
                r.Lane == OutboxLane.Local);
    }

    [Fact]
    public async Task A_despatch_against_a_Failed_reservation_moves_nothing()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 2);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 3)]));
        await EventuallyStatus(order, "Failed");
        int staged = (await fixture.OutboxAsync()).Count;

        await PublishAsync(ShipmentDispatchedFor(order));

        (await StatusAsync(order)).ShouldBe("Failed");
        (await Available(product)).ShouldBe(2);
        (await fixture.OutboxAsync()).Count.ShouldBe(staged, "no §3.2 event describes despatch");
    }

    [Fact]
    public async Task A_second_despatch_after_Fulfilled_moves_nothing_more()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));
        await EventuallyStatus(order, "Reserved");
        await PublishAsync(ShipmentDispatchedFor(order));
        await EventuallyStatus(order, "Fulfilled");
        int staged = (await fixture.OutboxAsync()).Count;

        await PublishAsync(ShipmentDispatchedFor(order));

        (await fixture.OutboxAsync()).Count.ShouldBe(staged, "no §3.2 event describes a second despatch");
        (await StockRows.CommittedAsync(fixture, product))
            .ShouldBe(0, "the second despatch found nothing held to move");
    }

    /// <summary>The race <c>GetForUpdateAsync</c>'s lock settles: either ordering passes, and no third state.</summary>
    [Fact]
    public async Task A_cancellation_and_a_despatch_for_one_order_arriving_together_end_in_exactly_one_state()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));
        await EventuallyStatus(order, "Reserved");

        OrderCancelled cancellation = OrderCancelledFor(order);
        ShipmentDispatched despatch = ShipmentDispatchedFor(order);

        await Task.WhenAll(
            PublishAsync(cancellation, drain: false),
            PublishAsync(despatch, drain: false));

        await Eventually(
            () => fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM inventory.InboxMessages
                WHERE Endpoint = {0}
                    AND MessageId IN ({1}, {2})
                """,
                MessagingRegistration.EventsQueue,
                cancellation.MessageId,
                despatch.MessageId),
            expected: 2,
            because: "both deliveries are consumed; the loser blocked on the winner's row lock and then " +
                "read its commit");
        string status = await StatusAsync(order);
        decimal available = await Available(product);
        decimal reserved = await StockRows.CommittedAsync(fixture, product);
        (status, available, reserved).ShouldBeOneOf(
            ("Released", 3m, 0m),
            ("Fulfilled", 1m, 0m));
        (await fixture.OutboxAsync())
            .Count(r => r.MessageType.Contains("StockReleased", StringComparison.Ordinal) &&
                r.Lane == OutboxLane.Broker)
            .ShouldBe(1, "whichever won, the cancellation published the postcondition exactly once");
    }

    [Fact]
    public async Task An_amendment_moves_the_held_reservation_and_the_despatch_takes_what_was_packed()
    {
        var lowered = Guid.CreateVersion7();
        var raised = Guid.CreateVersion7();
        await SeedStock(lowered, 3);
        await SeedStock(raised, 3);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(lowered, 2), new StockLine(raised, 1)]));
        await EventuallyStatus(order, "Reserved");
        int levels = await LevelEventsAsync();

        await PublishAsync(OrderAmendedFor(order, 1, (lowered, 1.5m), (raised, 1.25m)));

        (await RevisionAsync(order)).ShouldBe(1);
        (await StockRows.CommittedAsync(fixture, lowered)).ShouldBe(1.5m);
        (await StockRows.CommittedAsync(fixture, raised)).ShouldBe(1.25m);
        (await Available(lowered)).ShouldBe(1.5m, "the stock a lowered line frees is sold again");
        (await Available(raised)).ShouldBe(1.75m);
        (await LevelEventsAsync()).ShouldBe(levels + 2, "each moved product publishes its level");

        await PublishAsync(ShipmentDispatchedFor(order));

        await EventuallyStatus(order, "Fulfilled");
        (await StockRows.OnHandAsync(fixture, lowered)).ShouldBe(1.5m);
        (await StockRows.OnHandAsync(fixture, raised)).ShouldBe(1.75m);
    }

    [Fact]
    public async Task An_amendment_past_what_an_order_is_placed_within_moves_the_reservation()
    {
        var weighed = Guid.CreateVersion7();
        var removed = Guid.CreateVersion7();
        await SeedStock(weighed, 2000);
        await SeedStock(removed, 3);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(weighed, 950), new StockLine(removed, 1)]));
        await EventuallyStatus(order, "Reserved");

        const decimal packed = OrderLimits.MaxQuantity + 11;
        await PublishAsync(OrderAmendedFor(order, 1, (weighed, packed), (removed, 0m)));

        (await RevisionAsync(order)).ShouldBe(1);
        (await StockRows.CommittedAsync(fixture, weighed)).ShouldBe(packed);
        (await StockRows.CommittedAsync(fixture, removed)).ShouldBe(0);
    }

    [Fact]
    public async Task An_amendment_holds_a_product_at_the_location_its_line_names()
    {
        var second = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            "INSERT INTO inventory.Locations (Id, Code, Name, Rank, Enabled) VALUES ({0}, 'SECOND', 'Second', 1, 1)",
            second);
        var here = Guid.CreateVersion7();
        var there = Guid.CreateVersion7();
        var added = Guid.CreateVersion7();
        await SeedStock(here, 3);
        await StockRows.SeedAsync(fixture, here, 3, location: second);
        await StockRows.SeedAsync(fixture, there, 3, location: second);
        await StockRows.SeedAsync(fixture, added, 3, location: second);
        var order = Guid.CreateVersion7();
        await SendAsync(
            new ReserveStock(order, [new StockLine(here, 2), new StockLine(there, 1) { LocationId = second }]));
        await EventuallyStatus(order, "Reserved");

        OrderAmended removed = OrderAmendedFor(order, 1, (here, 0m), (there, 1m), (added, 2m));
        await PublishAsync(removed with { Lines = [.. removed.Lines.Select(l => l with { LocationId = second })] });
        (await HeldAsync(order, added)).ShouldBe(second, "and not where the lowest product is held");

        // The product comes back on a line of its own, taken from the other location.
        OrderAmended back = OrderAmendedFor(order, 2, (here, 0m), (here, 1m), (there, 1m), (added, 2m));
        await PublishAsync(back with { Lines = [.. back.Lines.Select(l => l with { LocationId = second })] });

        (await HeldAsync(order, here)).ShouldBe(second);
        (await StockRows.CommittedAsync(fixture, here)).ShouldBe(1);
        await PublishAsync(ShipmentDispatchedFor(order));
        await EventuallyStatus(order, "Fulfilled");
    }

    [Fact]
    public async Task An_amendment_moves_a_held_line_to_another_location_or_says_it_could_not()
    {
        var second = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            "INSERT INTO inventory.Locations (Id, Code, Name, Rank, Enabled) VALUES ({0}, 'SECOND', 'Second', 1, 1)",
            second);
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        await StockRows.SeedAsync(fixture, product, 3, location: second);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));
        await EventuallyStatus(order, "Reserved");

        OrderAmended moved = OrderAmendedFor(order, 1, (product, 2m));
        await PublishAsync(moved with { Lines = [.. moved.Lines.Select(l => l with { LocationId = second })] });

        (await HeldAsync(order, product)).ShouldBe(second);
        (await StockRows.CommittedAsync(fixture, product)).ShouldBe(2);
        (await MoveFailuresAsync()).ShouldBe(0);

        var nowhere = Guid.CreateVersion7();
        OrderAmended refused = OrderAmendedFor(order, 2, (product, 2m));
        await PublishAsync(refused with { Lines = [.. refused.Lines.Select(l => l with { LocationId = nowhere })] });

        (await RevisionAsync(order)).ShouldBe(2);
        (await HeldAsync(order, product)).ShouldBe(second, "a refused move loses nothing");
        (await MoveFailuresAsync()).ShouldBe(1);
        (await fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM inventory.LocationStocks WHERE LocationId = {0}",
                nowhere))
            .ShouldBe(0, "a location that does not exist gets no stock row");
    }

    private async Task<int> MoveFailuresAsync() =>
        (await fixture.OutboxAsync()).Count(r =>
            r.MessageType.Contains("StockMoveFailed", StringComparison.Ordinal) && r.Lane == OutboxLane.Broker);

    private Task<Guid> HeldAsync(Guid order, Guid product) =>
        fixture.ScalarAsync<Guid>(
            "SELECT Value = LocationId FROM inventory.ReservationLines WHERE OrderId = {0} AND ProductId = {1}",
            order,
            product);

    [Fact]
    public async Task A_revision_already_passed_moves_nothing()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));
        await EventuallyStatus(order, "Reserved");

        await PublishAsync(OrderAmendedFor(order, 2, (product, 1m)));
        await PublishAsync(OrderAmendedFor(order, 1, (product, 0.5m)));

        (await RevisionAsync(order)).ShouldBe(2);
        (await StockRows.CommittedAsync(fixture, product)).ShouldBe(1, "a stale revision would undo the later one");
    }

    [Fact]
    public async Task An_amendment_for_a_released_reservation_moves_nothing()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 3);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));
        await EventuallyStatus(order, "Reserved");
        await PublishAsync(OrderCancelledFor(order));
        await EventuallyStatus(order, "Released");

        await PublishAsync(OrderAmendedFor(order, 1, (product, 1m)));

        (await RevisionAsync(order)).ShouldBe(0);
        (await Available(product)).ShouldBe(3);
        (await StockRows.CommittedAsync(fixture, product)).ShouldBe(0);
    }

    [Fact]
    public async Task An_increase_the_ledger_cannot_cover_is_held_in_part_and_recorded_as_a_shortfall()
    {
        var product = Guid.CreateVersion7();
        await SeedStock(product, 2);
        var order = Guid.CreateVersion7();
        await SendAsync(new ReserveStock(order, [new StockLine(product, 2)]));
        await EventuallyStatus(order, "Reserved");

        await PublishAsync(OrderAmendedFor(order, 1, (product, 2.5m)));

        (await RevisionAsync(order)).ShouldBe(1, "a shortfall does not fail the amendment: the goods are packed");
        (await StockRows.CommittedAsync(fixture, product)).ShouldBe(2);
        (await fixture.ScalarAsync<decimal>(
                """
                SELECT Value = Quantity
                FROM inventory.ReservationShortfalls
                WHERE OrderId = {0}
                    AND Revision = 1
                    AND ProductId = {1}
                """,
                order,
                product))
            .ShouldBe(0.5m);
        (await fixture.OutboxAsync()).ShouldContain(
            r => r.MessageType.Contains("AmendmentShortfallDomainEvent", StringComparison.Ordinal) &&
                r.Lane == OutboxLane.Local);
    }

    private static OrderAmended OrderAmendedFor(
        Guid orderId,
        int revision,
        params (Guid Product, decimal Quantity)[] lines) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId,
            Revision = revision,
            TotalAmount = lines.Sum(l => l.Quantity),
            Currency = "GBP",
            Lines =
            [
                .. lines.Select(l => new AmendedLine(Guid.CreateVersion7(), l.Product, "kg", 2m, l.Quantity, 1m))
            ]
        };

    private Task<int> RevisionAsync(Guid orderId) =>
        fixture.ScalarAsync<int>("SELECT Value = Revision FROM inventory.Reservations WHERE OrderId = {0}", orderId);

    private async Task<int> LevelEventsAsync() =>
        (await fixture.OutboxAsync()).Count(r =>
            r.MessageType.Contains("StockLevelChanged", StringComparison.Ordinal) && r.Lane == OutboxLane.Broker);

    private static OrderCancelled OrderCancelledFor(Guid orderId) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = orderId,
        CustomerId = Guid.CreateVersion7(),
        Reason = CancelReasons.CustomerRequest
    };

    private static ShipmentDispatched ShipmentDispatchedFor(Guid orderId) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = orderId,
        TrackingNumber = $"TRACK-{Guid.CreateVersion7()}"
    };

    /// <summary>Publishes with both transport headers pinned from the contract, as §9.1 requires.</summary>
    /// <param name="drain">False only where two deliveries must overlap.</param>
    private async Task PublishAsync<T>(T message, bool drain = true)
        where T : class, IIntegrationEvent
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IPublishEndpoint publisher = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();

        // Bounded: a broker refusing the exchange's declaration leaves the publish waiting with no answer.
        using CancellationTokenSource budget =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(ReservationTestSupport.DeliveryBudget);

        await publisher.Publish(
            message,
            c =>
            {
                c.MessageId = message.MessageId;
                c.CorrelationId = message.CorrelationId;
            },
            budget.Token);

        if (drain)
        {
            await Eventually(
                async () => (await fixture.InboxAsync(message.MessageId))
                    .Count(r => r.Endpoint == MessagingRegistration.EventsQueue),
                expected: 1,
                because: "the inbox row commits after the consumer returns, which is what makes this a " +
                    "wait for delivery rather than for the publish");
        }
    }

    // Thin forwarders onto ReservationTestSupport.
    private Task SeedStock(Guid product, int available) =>
        ReservationTestSupport.SeedStock(fixture, product, available);

    private Task<decimal> Available(Guid product) =>
        ReservationTestSupport.Available(fixture, product);

    private Task<string> StatusAsync(Guid orderId) =>
        ReservationTestSupport.StatusAsync(fixture, orderId);

    private Task EventuallyStatus(Guid orderId, string expected) =>
        ReservationTestSupport.EventuallyStatus(fixture, orderId, expected);

    private static Task Eventually(Func<Task<int>> read, int expected, string because) =>
        ReservationTestSupport.Eventually(read, expected, because);

    private Task<Guid> SendAsync<T>(T command, bool drain = true)
        where T : class =>
        ReservationTestSupport.SendAsync(fixture, command, drain);

    private HttpClient Admin() => ReservationTestSupport.Admin(fixture);
}
