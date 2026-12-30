using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Common.Application;
using Common.Contracts;
using Common.Contracts.Inventory.V1;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Shipping.V1;
using Common.Infrastructure.Inbox;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ordering.Application.Orders;
using Ordering.Application.Orders.CancelOrder;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Messaging;
using Ordering.TestSupport;
using Shouldly;
using Xunit;
// Aliased because Common.Application has a DependencyInjection too.
using DependencyInjection = Ordering.Infrastructure.Messaging.DependencyInjection;
using MessagingEndpoints = Ordering.Infrastructure.Messaging.Endpoints;

namespace Ordering.Api.Tests;

/// <summary>The saga's EF repository and endpoint against real SQL Server and a real broker (§9.6).</summary>
/// <remarks>§12.5's harness replaces the repository and transport with doubles, so these halves live here.</remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class OrderFulfilmentSagaEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Customer = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    /// <summary>A span the retry ladder cannot outrun: its limit in waits, none longer than its ceiling
    /// (§9.8).</summary>
    private static readonly TimeSpan LadderBound = RetryPolicy.MaxInterval * RetryPolicy.RetryLimit;

    /// <summary>Every message this test published, so the teardown can wait for its inbox rows.</summary>
    private readonly List<(Guid MessageId, string Endpoint)> _published = [];

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    /// <summary>
    /// Waits for each delivery's inbox row, written after the consumer returns (§9.5), so the next reset
    /// cannot truncate under a commit still in flight.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        foreach ((Guid messageId, string endpoint) in _published)
        {
            await Eventually(
                async () => (await InboxRowsAsync(messageId, endpoint)).Count,
                expected: 1,
                because: $"a delivery still running when the next test resets is a flake in that test " +
                    $"— {endpoint}, for message {messageId}");
        }
    }

    [Fact]
    public async Task The_instance_is_persisted_across_a_transition_and_deleted_on_finalise()
    {
        var orderId = Guid.CreateVersion7();

        await PublishPlacedAsync(orderId, Guid.CreateVersion7());

        await Eventually(
            () => SagaRowsAsync(orderId),
            expected: 1,
            because: "AddSagaStateMachine's EntityFrameworkRepository is what writes this row, and the " +
                "harness suite replaces it with an in-memory double");

        (await fixture.ScalarAsync<string>(
            "SELECT Value = CurrentState FROM ordering.OrderFulfilmentStates WHERE CorrelationId = {0}",
            orderId))
            .ShouldBe("AwaitingStock", "the state column is the mapping under test, not the transition");

        // A failure that finalises immediately, so the delete is observable without waiting out a timeout.
        await PublishReservationFailedAsync(orderId, Guid.CreateVersion7());

        await Eventually(
            () => SagaRowsAsync(orderId),
            expected: 0,
            because: "SetCompletedWhenFinalized deletes the instance, which is why §9.6's diagram has no " +
                "Cancelled state — and nothing else in the suite watches that it really does");
    }

    [Fact]
    public async Task A_command_sent_through_the_bus_outbox_stays_in_the_placing_trace()
    {
        // ADR-032's outbox, not §9.4's table: MassTransit stores the context with the message itself, so the
        // saga's ReserveStock joins the trace that published OrderPlaced. Measured here rather than assumed.
        ConcurrentQueue<Activity> stopped = new();
        using ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name is "Request" or "MassTransit",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stopped.Enqueue
        };
        ActivitySource.AddActivityListener(listener);

        using ActivitySource requests = new("Request");
        var orderId = Guid.CreateVersion7();
        ActivityTraceId trace;

        using (Activity request = requests.StartActivity("request").ShouldNotBeNull())
        {
            trace = request.TraceId;
            await PublishPlacedAsync(orderId, Guid.CreateVersion7());
        }

        await Eventually(
            () => Task.FromResult(stopped.Any(a =>
                a.Kind == ActivityKind.Producer &&
                a.TraceId == trace &&
                Equals(a.GetTagItem("messaging.destination.name"), MessagingEndpoints.InventoryQueue.AbsolutePath))),
            expected: true,
            because: "the saga's send to Inventory left the bus outbox in a trace of its own");
    }

    [Fact]
    public async Task A_cancellation_that_overtakes_its_placement_is_rescued_by_the_retry()
    {
        // §9.8's retries give the placement time to land, which §12.5's harness cannot show. The placement is
        // published only once the cancellation's first delivery has run its load, so it cannot win the race.
        var orderId = Guid.CreateVersion7();

        await PublishCancelledAsync(orderId, Guid.CreateVersion7(), CancelOrigins.User);
        DateTimeOffset cancelled = DateTimeOffset.UtcNow;

        await Eventually(
            () => Task.FromResult(fixture.Factory.SagaStatements.Loaded.Contains(orderId)),
            expected: true,
            because: "the cancellation's first delivery looks for its instance before anything else can create one");

        (await SagaRowsAsync(orderId)).ShouldBe(
            0,
            "nothing has created an instance yet, so the delivery that has " +
                "already run found none");

        await PublishPlacedAsync(orderId, Guid.CreateVersion7());

        // The row first, since ScalarAsync throws on an empty result rather than answering.
        await Eventually(
            () => SagaRowsAsync(orderId),
            expected: 1,
            because: "the placement creates the instance the retry needs");

        // The retry that rescues it is timed from the cancellation, not from the row, and under load it can be
        // the ladder's last rung; so the wait runs from the cancellation to the end of the ladder.
        await Eventually(
            () => fixture.ScalarAsync<string>(
                "SELECT Value = CurrentState FROM ordering.OrderFulfilmentStates WHERE CorrelationId = {0}",
                orderId),
            expected: "Compensating",
            because: "a retried delivery has to correlate to the instance the " +
                "placement created and compensate, not reach the error queue",
            until: cancelled + LadderBound + DeliveryBudget);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_parcel_that_left_a_cancelled_order_is_reviewed_whatever_order_its_events_came_in(
        bool confirmedFirst)
    {
        // The outbox is not drained here, so the saga hears only what this test publishes, in its order (ADR-437).
        Guid orderId = await fixture.SeedOrderAsync(Customer);
        await PublishPlacedAsync(orderId, Guid.CreateVersion7());
        await EventuallySagaIs(orderId, "AwaitingStock");
        await PublishReservedAsync(orderId, Guid.CreateVersion7());
        await EventuallySagaIs(orderId, "AwaitingPayment");
        await EventuallyOrderIs(orderId, "AwaitingPayment");
        await PublishToSagaAsync(new PaymentAuthorised
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId,
            Reference = "psp-crossed",
            Amount = 19.99m,
            Currency = "EUR"
        });
        await EventuallyOrderIs(orderId, "Packed");

        await using (AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope())
        {
            Result cancelled = await scope.ServiceProvider
                .GetRequiredService<IDispatcher>()
                .SendAsync(
                    new CancelOrderCommand(orderId, CancellationReason.CustomerRequest, CommandOrigin.System),
                    TestContext.Current.CancellationToken);
            cancelled.IsSuccess.ShouldBeTrue("the order has not heard of the despatch yet");
        }

        await PublishCancelledAsync(orderId, Guid.CreateVersion7(), CancelOrigins.User);
        await EventuallySagaIs(orderId, "Compensating");

        if (confirmedFirst)
            await PublishToSagaAsync(Confirmed(orderId));

        await PublishReleasedAsync(orderId, Guid.CreateVersion7());
        await Eventually(() => SagaRowsAsync(orderId), expected: 0, because: "the release finalises the instance");

        if (!confirmedFirst)
            await PublishToSagaAsync(Confirmed(orderId));

        await PublishToSagaAsync(new ShipmentDispatched
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId,
            TrackingNumber = "TRACK-CROSSED"
        });

        await Eventually(
            async () => (await fixture.InboxAsync()).Count(r => r.Endpoint == DependencyInjection.CommandsQueue),
            expected: confirmedFirst ? 4 : 3,
            because: "ConfirmOrder, CancelOrder and MarkOrderShipped, and the flag only a live saga sends");
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.OrderReviews WHERE OrderId = {0} AND Reason = {1}",
            orderId,
            ReviewReasons.CancelledAfterConfirmation))
            .ShouldBe(1, "a parcel that left a cancelled order is a person's to bring back");
        await EventuallyOrderIs(orderId, "Cancelled");
    }

    [Fact]
    public async Task An_observed_cancellation_is_persisted_and_withholds_the_authorisation()
    {
        // The flag is written by one delivery and read by a later one, across the EF mapping §12.5's double replaces.
        var orderId = Guid.CreateVersion7();

        await PublishPlacedAsync(orderId, Guid.CreateVersion7());

        await Eventually(
            () => SagaRowsAsync(orderId),
            expected: 1,
            because: "the arrange half");

        // Inventory releasing off an OrderCancelled this saga has not consumed (ADR-029).
        await PublishReleasedAsync(orderId, Guid.CreateVersion7());

        await Eventually(
            () => fixture.ScalarAsync<int>(
                """
                SELECT Value = CAST(CancellationObserved AS int)
                FROM ordering.OrderFulfilmentStates
                WHERE CorrelationId = {0}
                """,
                orderId),
            expected: 1,
            because: "the recording branch has to reach the COLUMN, which is the " +
                "half a saga harness with an in-memory repository cannot prove");

        var reservedId = Guid.CreateVersion7();
        await PublishReservedAsync(orderId, reservedId);

        // Fenced on the inbox row, written after the consumer returns (§9.5), since the state already reads
        // AwaitingStock before the delivery.
        await Eventually(
            async () => (await SagaInboxRowsAsync(reservedId)).Count,
            expected: 1,
            because: "the state below is only evidence once this delivery has been " +
                "handled");

        (await fixture.ScalarAsync<string>(
            "SELECT Value = CurrentState FROM ordering.OrderFulfilmentStates WHERE CorrelationId = {0}",
            orderId))
            .ShouldBe(
                "AwaitingStock",
                "an unguarded StockReserved sends AuthorisePayment and moves to " +
                "AwaitingPayment; the state column is where withholding is visible " +
                "without a harness to count sends with");
    }

    [Fact]
    public async Task A_row_this_build_writes_defaults_the_retained_CustomerId_to_empty()
    {
        // ADR-028's expand half: the instance does not write CustomerId, and §15.5's previous release may read
        // it, where Guid.Empty names nobody.
        var orderId = Guid.CreateVersion7();

        await PublishPlacedAsync(orderId, Guid.CreateVersion7());

        await Eventually(
            () => SagaRowsAsync(orderId),
            expected: 1,
            because: "the row has to exist before its column values mean anything");

        (await fixture.ScalarAsync<Guid>(
            "SELECT Value = CustomerId FROM ordering.OrderFulfilmentStates WHERE CorrelationId = {0}",
            orderId))
            .ShouldBe(
                Guid.Empty,
                "the instance does not write this column, so the database default is the only thing " +
                "that can have supplied it — and empty is what makes an old build's read name nobody");
    }

    [Fact]
    public async Task The_retained_CustomerId_column_carries_a_default_constraint()
    {
        // The mechanism, asserted apart because a row could read empty because something wrote Guid.Empty.
        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM sys.default_constraints d
            INNER JOIN sys.columns c
                ON c.object_id = d.parent_object_id
                AND c.column_id = d.parent_column_id
            WHERE d.parent_object_id = OBJECT_ID('ordering.OrderFulfilmentStates')
                AND c.name = 'CustomerId'
            """))
            .ShouldBe(
                1,
                "§15.5 forbids dropping a column the previous release still writes, so the column " +
                "survives this release with a default that lets this build's INSERT omit it");
    }

    [Fact]
    public async Task A_replayed_OrderPlaced_does_not_restart_a_finished_saga()
    {
        // A finalised saga has no row, so an at-least-once replay (§9.4) of the initial event would start it again.
        var orderId = Guid.CreateVersion7();
        var messageId = Guid.CreateVersion7();

        await PublishPlacedAsync(orderId, messageId);
        await Eventually(() => SagaRowsAsync(orderId), expected: 1, because: "the arrange half");

        // The filter writes its row in a commit of its own, after the saga's, so the replay needs it to match.
        await Eventually(
            async () => (await SagaInboxRowsAsync(messageId)).Count,
            expected: 1,
            because: "the first delivery's inbox row, which the replay has to find");

        await PublishReservationFailedAsync(orderId, Guid.CreateVersion7());
        await Eventually(() => SagaRowsAsync(orderId), expected: 0, because: "the saga must finish first");

        // Counted by the filter itself, so the wait is on the replay's own drop and not on another message.
        using SemaphoreSlim suppressed = new(0);
        using MeterListener listener = InboxSuppression.Listen(
            nameof(OrderPlaced),
            DependencyInjection.FulfilmentSagaQueue,
            suppressed);

        // The same message, again, which is what the outbox does after a crash.
        await PublishPlacedAsync(orderId, messageId);

        (await suppressed.WaitAsync(DeliveryBudget, TestContext.Current.CancellationToken))
            .ShouldBeTrue("the saga's inbox has to drop the replay, not run it and start the saga again");

        (await SagaRowsAsync(orderId)).ShouldBe(
            0,
            "a replayed OrderPlaced must not start fulfilment again — a second ReserveStock and a second " +
            "AuthorisePayment for one order is a double charge, and the row is the observable half of it");
    }

    [Fact]
    public async Task An_expiry_carrying_a_message_id_passes_the_endpoints_inbox_filter()
    {
        // Published by hand, so it shows only the filter's half; ScheduledStockTimeoutTests drives one the saga
        // schedules through the outbox and the delayed exchange.
        var orderId = Guid.CreateVersion7();

        await PublishPlacedAsync(orderId, Guid.CreateVersion7());
        await Eventually(() => SagaRowsAsync(orderId), expected: 1, because: "the arrange half");

        await PublishExpiredAsync(orderId, Guid.CreateVersion7());

        await Eventually(
            () => SagaRowsAsync(orderId),
            expected: 0,
            because: "the stock timeout cancels the order and finalises — if the filter had rejected the " +
                "message for want of a MessageId, the row would still be there");
    }

    [Fact]
    public async Task Two_events_for_one_instance_arriving_together_are_both_consumed()
    {
        // Two events in flight together; this does not pin ConcurrencyMode.Pessimistic, since the endpoint may
        // drain them back to back.
        var orderId = Guid.CreateVersion7();

        await PublishPlacedAsync(orderId, Guid.CreateVersion7());
        await Eventually(() => SagaRowsAsync(orderId), expected: 1, because: "the arrange half");

        Guid reservedId = Guid.CreateVersion7();
        Guid expiredId = Guid.CreateVersion7();

        await Task.WhenAll(
            PublishReservedAsync(orderId, reservedId),
            PublishExpiredAsync(orderId, expiredId));

        // InboxFilter writes its row only after the consumer returns, so a faulted consume leaves none.
        await Eventually(
            async () => (await SagaInboxRowsAsync(reservedId)).Count + (await SagaInboxRowsAsync(expiredId)).Count,
            expected: 2,
            because: "a row is written only once its consumer returns, so a transition that faulted on " +
                "the instance the other one changed leaves this at one");

        // Less than it looks, since the primary key on CorrelationId already forbids a second row.
        (await SagaRowsAsync(orderId)).ShouldBeLessThanOrEqualTo(
            1,
            "one instance or none — never two for one CorrelationId");
    }

    [Fact]
    public async Task The_sagas_sends_are_committed_with_its_instance_rather_than_buffered()
    {
        // ADR-032 in its effect: an InboxState row in the saga's transaction, stamped with LastSequenceNumber once
        // the sends staged beside it are delivered, which an in-memory outbox never writes.
        var orderId = Guid.CreateVersion7();
        var placedId = Guid.CreateVersion7();

        await PublishPlacedAsync(orderId, placedId);

        await Eventually(
            () => SagaRowsAsync(orderId),
            expected: 1,
            because: "the arrange half — nothing below can be true before the transition has run");

        // Anti-vacuity: without this, a WHERE matching nothing would read like a delivery not yet made.
        await Eventually(
            () => TransactionalInboxRowsAsync(placedId, deliveredOnly: false),
            expected: 1,
            because: "UseEntityFrameworkOutbox writes this row inside the saga's transaction; with the " +
                "in-memory outbox on the endpoint instead, ordering.InboxState is never written at all");

        await Eventually(
            () => TransactionalInboxRowsAsync(placedId, deliveredOnly: true),
            expected: 1,
            because: "LastSequenceNumber is stamped once the messages staged in ordering.OutboxMessage " +
                "have been delivered — which is the proof they were staged there and not in a " +
                "process-local buffer that a crash would have discarded (ADR-032)");
    }

    [Fact]
    public async Task A_message_takes_two_outbox_transactions_rather_than_four()
    {
        // Each pass but the first adds one to ReceiveCount, so a finished row reads the passes less one: one here,
        // three under MassTransit's own factory, which commits the insert, consume, delivery and removal apart.
        var orderId = Guid.CreateVersion7();
        var placedId = Guid.CreateVersion7();

        await PublishPlacedAsync(orderId, placedId);

        // Delivered and removed commit together here, so a row read between them would be MassTransit's.
        await Eventually(
            () => fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM ordering.InboxState i
                WHERE i.MessageId = {0}
                    AND i.Delivered IS NOT NULL
                    AND i.LastSequenceNumber IS NOT NULL
                    AND NOT EXISTS (
                        SELECT 1
                        FROM ordering.OutboxMessage o
                        WHERE o.InboxMessageId = i.MessageId
                            AND o.InboxConsumerId = i.ConsumerId)
                """,
                placedId),
            expected: 1,
            because: "the arrange half: the transition staged its sends, delivered them and removed them");

        (await fixture.ScalarAsync<int>(
            "SELECT Value = ReceiveCount FROM ordering.InboxState WHERE MessageId = {0}",
            placedId))
            .ShouldBe(
                1,
                "two transactions, the insert with the consume and the delivery with the removal (ADR-174); " +
                    "three is MassTransit's factory back on the endpoint");
    }

    [Fact]
    public async Task Only_the_sagas_row_lock_is_serializable_and_the_outbox_reads_are_read_committed()
    {
        // ADR-112 as the host sends it: the registration test pins each half, and only this one shows the
        // repository took the hinted statement and both ran in the transaction the outbox opened.
        var orderId = Guid.CreateVersion7();
        var placedId = Guid.CreateVersion7();

        await PublishPlacedAsync(orderId, placedId);

        await Eventually(
            () => TransactionalInboxRowsAsync(placedId, deliveredOnly: true),
            expected: 1,
            because: "the arrange half: the transition has committed and its sends have been delivered");

        SagaStatement[] statements = [.. fixture.Factory.SagaStatements.Statements];

        SagaStatement[] hinted =
        [
            .. statements.Where(s => s.Text.Contains("OrderFulfilmentStates WITH (UPDLOCK, ROWLOCK, SERIALIZABLE)"))
        ];
        hinted.ShouldNotBeEmpty(
            "the repository's Pessimistic load is the hinted statement, or no key-range lock holds a " +
            "CorrelationId that has no row yet");
        hinted.ShouldAllBe(
            s => s.IsolationLevel == IsolationLevel.ReadCommitted,
            "the load joins the transaction the outbox opens, so the hint is the only serializable part of it");

        // This suite's own reads run outside a transaction, so only the host's are judged. Non-empty, or the
        // level check below passes without a single delivery read.
        SagaStatement[] outbox =
        [
            .. statements.Where(s => s.Text.Contains("[OutboxMessage]") && s.IsolationLevel is not null)
        ];
        outbox.ShouldNotBeEmpty("the delivery reads MassTransit's table, so a recorder that saw none is blind");
        outbox.ShouldAllBe(
            s => s.IsolationLevel == IsolationLevel.ReadCommitted,
            "a Serializable read of OutboxMessage is the range lock that deadlocked the endpoint (ADR-112)");
    }

    [Fact]
    public async Task The_scheduled_timeout_keeps_its_delay_through_the_outbox()
    {
        // The half LastSequenceNumber cannot see: a zeroed delay would expire the stock timeout at once. Read from
        // the send the outbox makes to the broker, which carries what is left of the delay.
        var orderId = Guid.CreateVersion7();
        ScheduledSends sends = new();
        using ConnectHandle observed = fixture.Factory.Services.GetRequiredService<IBus>().ConnectSendObserver(sends);
        DateTimeOffset placed = DateTimeOffset.UtcNow;

        await PublishPlacedAsync(orderId, Guid.CreateVersion7());

        await Eventually(
            () => SagaRowsAsync(orderId),
            expected: 1,
            because: "the arrange half — the schedule is armed by the transition into AwaitingStock");

        Guid token = await fixture.ScalarAsync<Guid>(
            "SELECT Value = StockTimeoutTokenId FROM ordering.OrderFulfilmentStates WHERE CorrelationId = {0}",
            orderId);
        await Eventually(
            () => Task.FromResult(sends.Delays.ContainsKey(token)),
            expected: true,
            because: "the outbox delivers the armed StockTimeout to the broker under its token");

        TimeSpan armed = fixture.Factory.Services.GetRequiredService<IOptions<OrderFulfilmentTimeouts>>().Value
            .StockTimeoutDelay;
        sends.Delays[token].ShouldNotBeNull().ShouldBeInRange(
            armed - (DateTimeOffset.UtcNow - placed),
            armed,
            "§9.6 arms StockTimeout on this transition; a stripped or zeroed delay delivers StockReservationExpired " +
                "at once, and AwaitingStock handles it");
    }

    /// <summary>The delay each scheduled send carries to the broker, by the token the saga keeps for it.</summary>
    private sealed class ScheduledSends : ISendObserver
    {
        public ConcurrentDictionary<Guid, TimeSpan?> Delays { get; } = new();

        public Task PreSend<T>(SendContext<T> context)
            where T : class
        {
            if (context.Headers.Get<Guid>(MessageHeaders.SchedulingTokenId) is Guid token)
                Delays[token] = context.Delay;

            return Task.CompletedTask;
        }

        public Task PostSend<T>(SendContext<T> context)
            where T : class =>
            Task.CompletedTask;

        public Task SendFault<T>(SendContext<T> context, Exception exception)
            where T : class =>
            Task.CompletedTask;
    }

    /// <summary>Rows in <c>ordering.InboxState</c> for one message, ADR-032's table rather than §9.5's.</summary>
    /// <param name="deliveredOnly">Narrows to rows whose staged messages have been sent.</param>
    private Task<int> TransactionalInboxRowsAsync(Guid messageId, bool deliveredOnly) =>
        fixture.ScalarAsync<int>(
            deliveredOnly
                ? """
                    SELECT Value = COUNT(*)
                    FROM ordering.InboxState
                    WHERE MessageId = {0}
                        AND LastSequenceNumber IS NOT NULL
                    """
                : """
                    SELECT Value = COUNT(*)
                    FROM ordering.InboxState
                    WHERE MessageId = {0}
                    """,
            messageId);

    /// <summary>One message's inbox rows on one endpoint, since §9.5's inbox key is the pair.</summary>
    private async Task<IReadOnlyList<InboxMessage>> InboxRowsAsync(Guid messageId, string endpoint) =>
        [.. (await fixture.InboxAsync()).Where(r => r.MessageId == messageId && r.Endpoint == endpoint)];

    private Task<IReadOnlyList<InboxMessage>> SagaInboxRowsAsync(Guid messageId) =>
        InboxRowsAsync(messageId, DependencyInjection.FulfilmentSagaQueue);

    private Task<int> SagaRowsAsync(Guid orderId) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.OrderFulfilmentStates WHERE CorrelationId = {0}",
            orderId);

    private Task EventuallySagaIs(Guid orderId, string state) =>
        Eventually(
            () => fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM ordering.OrderFulfilmentStates " +
                "WHERE CorrelationId = {0} AND CurrentState = {1}",
                orderId,
                state),
            expected: 1,
            because: $"the saga must reach {state}");

    private Task EventuallyOrderIs(Guid orderId, string status) =>
        Eventually(
            () => fixture.ScalarAsync<string>("SELECT Value = Status FROM ordering.Orders WHERE Id = {0}", orderId),
            expected: status,
            because: $"the order must reach {status}");

    private static OrderConfirmed Confirmed(Guid orderId) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = orderId,
        CustomerId = Customer,
        TotalAmount = 19.99m,
        Currency = "EUR",
        Lines = [new ConfirmedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "C62", 1m, 19.99m)],
        ErasedUnder = []
    };

    /// <summary>Publishes an event the saga alone consumes here, and returns once it has been handled.</summary>
    private async Task PublishToSagaAsync<T>(T message)
        where T : class, IIntegrationEvent
    {
        _published.Add((message.MessageId, DependencyInjection.FulfilmentSagaQueue));

        await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(
                message,
                c =>
                {
                    c.MessageId = message.MessageId;
                    c.CorrelationId = message.CorrelationId;
                },
                TestContext.Current.CancellationToken);

        await Eventually(
            async () => (await SagaInboxRowsAsync(message.MessageId)).Count,
            expected: 1,
            because: $"the next event must follow {typeof(T).Name}, not race it");
    }

    /// <summary>A scheduled expiry, published with an id the teardown can wait for.</summary>
    private async Task PublishExpiredAsync(Guid orderId, Guid messageId)
    {
        // The saga alone: nothing else binds a timeout.
        _published.Add((messageId, DependencyInjection.FulfilmentSagaQueue));

        await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(
                new StockReservationExpired(orderId),
                c => c.MessageId = messageId,
                TestContext.Current.CancellationToken);
    }

    private async Task PublishPlacedAsync(Guid orderId, Guid messageId)
    {
        OrderPlaced placed = new()
        {
            MessageId = messageId,
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId,
            CustomerId = Customer,
            TotalAmount = 19.99m,
            AuthorisationAmount = 19.99m,
            Currency = "EUR",
            Lines = [new PlacedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "C62", 1, 19.99m)],
            ErasedUnder = []
        };

        // Added once even when the same id is published twice, since the filter's replay writes no second row.
        if (!_published.Contains((messageId, DependencyInjection.FulfilmentSagaQueue)))
            _published.Add((messageId, DependencyInjection.FulfilmentSagaQueue));

        await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(
                placed,
                c =>
                {
                    c.MessageId = messageId;
                    c.CorrelationId = placed.CorrelationId;
                },
                TestContext.Current.CancellationToken);
    }

    private async Task PublishCancelledAsync(Guid orderId, Guid messageId, string origin)
    {
        OrderCancelled cancelled = new()
        {
            MessageId = messageId,
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId,
            CustomerId = Customer,
            Reason = CancelReasons.CustomerRequest,
            Origin = origin
        };

        _published.Add((messageId, DependencyInjection.FulfilmentSagaQueue));

        await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(
                cancelled,
                c =>
                {
                    c.MessageId = messageId;
                    c.CorrelationId = cancelled.CorrelationId;
                },
                TestContext.Current.CancellationToken);
    }

    private async Task PublishReleasedAsync(Guid orderId, Guid messageId)
    {
        StockReleased released = new()
        {
            MessageId = messageId,
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId
        };

        // The saga alone consumes StockReleased in this service.
        _published.Add((messageId, DependencyInjection.FulfilmentSagaQueue));

        await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(
                released,
                c =>
                {
                    c.MessageId = messageId;
                    c.CorrelationId = released.CorrelationId;
                },
                TestContext.Current.CancellationToken);
    }

    private async Task PublishReservedAsync(Guid orderId, Guid messageId)
    {
        StockReserved reserved = new()
        {
            MessageId = messageId,
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId
        };

        // Both: the saga correlates on StockReserved and StockReservedHandler records it on the aggregate.
        _published.Add((messageId, DependencyInjection.FulfilmentSagaQueue));
        _published.Add((messageId, DependencyInjection.StockEventsQueue));

        await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(
                reserved,
                c =>
                {
                    c.MessageId = messageId;
                    c.CorrelationId = reserved.CorrelationId;
                },
                TestContext.Current.CancellationToken);
    }

    private async Task PublishReservationFailedAsync(Guid orderId, Guid messageId)
    {
        StockReservationFailed failed = new()
        {
            MessageId = messageId,
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId,
            UnavailableProductIds = [Guid.CreateVersion7()]
        };

        // The saga alone consumes a failed reservation in this service.
        _published.Add((messageId, DependencyInjection.FulfilmentSagaQueue));

        await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(
                failed,
                c =>
                {
                    c.MessageId = messageId;
                    c.CorrelationId = failed.CorrelationId;
                },
                TestContext.Current.CancellationToken);
    }

    private static Task Eventually(Func<Task<int>> read, int expected, string because) =>
        Eventually<int>(read, expected, because);

    private static async Task Eventually<T>(
        Func<Task<T>> read,
        T expected,
        string because,
        DateTimeOffset? until = null)
    {
        DateTimeOffset deadline = until ?? DateTimeOffset.UtcNow + DeliveryBudget;
        T actual = default!;

        while (DateTimeOffset.UtcNow < deadline)
        {
            actual = await read();

            if (EqualityComparer<T>.Default.Equals(actual, expected))
                return;

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        actual.ShouldBe(expected, because);
    }
}
