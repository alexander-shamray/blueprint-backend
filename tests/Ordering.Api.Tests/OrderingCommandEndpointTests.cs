using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Common.Application;
using Common.Domain;
using Common.Contracts.Inventory.V1;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Receipts.V1;
using Common.Contracts.Shipping.V1;
using System.Text.Json;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application.Orders.FlagOrderForReview;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Messaging;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Shouldly;
using Xunit;
// Aliased because Common.Application has a DependencyInjection too.
using MessagingRegistration = Ordering.Infrastructure.Messaging.DependencyInjection;

namespace Ordering.Api.Tests;

/// <summary>Ordering's command queues (§9.4) and <c>ordering-stock-events</c> (§9.8), over the real broker.</summary>
/// <remarks>
/// The harness in <see cref="MessagingRegistrationTests"/> replaces the callback these endpoints live in, so
/// their bindings are asserted here over a real broker.
/// </remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class OrderingCommandEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Customer = Guid.Parse("55555555-5555-5555-5555-555555555555");

    /// <summary>A broker round trip on a loaded runner, bounded since an unbound endpoint never arrives.</summary>
    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    /// <summary>Every delivery this test started, with its endpoint, since one event can reach two queues.</summary>
    private readonly List<(Guid MessageId, string Endpoint)> _published = [];

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    /// <summary>Drains this test's deliveries, so the next reset cannot truncate under a live consumer.</summary>
    public async ValueTask DisposeAsync()
    {
        foreach ((Guid messageId, string endpoint) in _published)
        {
            await Eventually(
                async () => (await InboxRowsAsync(messageId, endpoint)).Count,
                expected: 1,
                because: "a delivery still running when the next test resets is a flake in that test");
        }
    }

    [Fact]
    public async Task A_reservation_from_Inventory_advances_the_order_over_the_broker()
    {
        // StockReserved through ordering-stock-events, StockReservedHandler and the dispatcher to Order.ConfirmStock.
        Guid orderId = await fixture.SeedOrderAsync(Customer);

        (await StatusAsync(orderId)).ShouldBe("AwaitingStock", "the arrange half is a claim too");

        await PublishStockReservedAsync(orderId, Guid.CreateVersion7());

        await EventuallyStatus(
            orderId,
            "AwaitingPayment",
            because: "the binding, the consumer, the handler's dispatch and the aggregate transition are " +
                "four links, and this is the only test that crosses all four");
    }

    [Fact]
    public async Task A_reservations_locations_are_recorded_on_the_orders_lines()
    {
        Guid orderId = await fixture.SeedOrderAsync(Customer);
        Guid product = await fixture.ScalarAsync<Guid>(
            "SELECT Value = ProductId FROM ordering.OrderLines WHERE OrderId = {0}",
            orderId);
        var location = Guid.CreateVersion7();

        await PublishStockReservedAsync(
            orderId,
            Guid.CreateVersion7(),
            lines: [new ReservedLine(product, 1m, location)]);

        await EventuallyStatus(orderId, "AwaitingPayment", because: "the answer says where, and still advances it");
        (await fixture.ScalarAsync<Guid>(
                "SELECT Value = LocationId FROM ordering.OrderLines WHERE OrderId = {0}",
                orderId))
            .ShouldBe(location);
    }

    [Fact]
    public async Task A_payment_reported_after_a_cancellation_raises_one_review_and_needs_no_saga()
    {
        // ADR-241: an order seeded with no saga instance, as one whose workflow has finalised is.
        Guid orderId = await fixture.SeedOrderAsync(Customer);

        await PublishLatePaymentAsync(orderId);
        await Eventually(
            () => ReviewCountAsync(orderId, ReviewReasons.PaymentAfterCancellation),
            expected: 1,
            because: "the type's exchange, the commands' queue, the handler and the review's insert are four links");

        // A second report of the same order is a second event, and the review's own insert absorbs it.
        await PublishLatePaymentAsync(orderId);
        await Eventually(
            async () => (await fixture.InboxAsync()).Count(r => r.Endpoint == MessagingRegistration.CommandsQueue),
            expected: 2,
            because: "both deliveries were handled");

        (await ReviewCountAsync(orderId, ReviewReasons.PaymentAfterCancellation)).ShouldBe(1);
    }

    [Fact]
    public async Task A_capture_refused_for_good_raises_one_review_and_needs_no_saga()
    {
        // ADR-257: the saga finalised on the despatch, so the order is seeded with no instance.
        Guid orderId = await fixture.SeedOrderAsync(Customer);

        await PublishCaptureFailedAsync(orderId);
        await Eventually(
            () => ReviewCountAsync(orderId, ReviewReasons.CaptureFailed),
            expected: 1,
            because: "the type's exchange, the commands' queue, the handler and the review's insert are four links");

        // A second report of the same order is a second event, and the review's own insert absorbs it.
        await PublishCaptureFailedAsync(orderId);
        await Eventually(
            async () => (await fixture.InboxAsync()).Count(r => r.Endpoint == MessagingRegistration.CommandsQueue),
            expected: 2,
            because: "both deliveries were handled");

        (await ReviewCountAsync(orderId, ReviewReasons.CaptureFailed)).ShouldBe(1);
        (await ReviewCountAsync(orderId, ReviewReasons.PaymentAfterCancellation)).ShouldBe(0);
    }

    [Fact]
    public async Task A_refund_refused_for_good_raises_one_review_an_order_and_needs_no_saga()
    {
        // ADR-258: a refund comes long after the saga ended, so the order is seeded with no instance.
        Guid orderId = await fixture.SeedOrderAsync(Customer);

        await PublishRefundFailedAsync(orderId);
        await Eventually(
            () => ReviewCountAsync(orderId, ReviewReasons.RefundFailed),
            expected: 1,
            because: "the type's exchange, the commands' queue, the handler and the review's insert are four links");

        // A second refund of the order that fails is a second event, and the review's own insert absorbs it.
        await PublishRefundFailedAsync(orderId);
        await Eventually(
            async () => (await fixture.InboxAsync()).Count(r => r.Endpoint == MessagingRegistration.CommandsQueue),
            expected: 2,
            because: "both deliveries were handled");

        (await ReviewCountAsync(orderId, ReviewReasons.RefundFailed)).ShouldBe(1);
        (await ReviewCountAsync(orderId, ReviewReasons.CaptureFailed)).ShouldBe(0);
    }

    [Fact]
    public async Task A_receipt_that_failed_becomes_the_orders_review()
    {
        // ADR-357: a receipt is due once the order is packed and paid for, so it too is seeded with no instance.
        Guid orderId = await fixture.SeedOrderAsync(Customer);

        await PublishReceiptFailedAsync(orderId);

        await Eventually(
            () => ReviewCountAsync(orderId, ReviewReasons.ReceiptFailed),
            expected: 1,
            because: "the type's exchange, the commands' queue, the handler and the review's insert are four links");
    }

    [Fact]
    public async Task A_redelivered_reservation_is_suppressed_by_the_inbox()
    {
        // ConfirmStock is not idempotent, so the inbox must drop the redelivery; scoped to this endpoint, since the
        // same id also leaves a row on the saga's queue.
        Guid orderId = await fixture.SeedOrderAsync(Customer);
        var messageId = Guid.CreateVersion7();

        await PublishStockReservedAsync(orderId, messageId);
        await EventuallyStatus(orderId, "AwaitingPayment", because: "the first delivery must land");

        await Eventually(
            async () => (await InboxRowsAsync(messageId, MessagingRegistration.StockEventsQueue)).Count,
            expected: 1,
            because: "a delivery that leaves no inbox row reached an endpoint with no filter on it");

        IReadOnlyList<InboxMessage> rows = await InboxRowsAsync(messageId, MessagingRegistration.StockEventsQueue);
        rows[0].Endpoint.ShouldBe(
            MessagingRegistration.StockEventsQueue,
            "the saga binds the same event on its own queue — a row from that endpoint would mean this " +
            "consumer was bound there instead, under a retry policy written for a state machine");

        // The same id again, counted by the filter itself: a duplicate that ran and was rejected leaves the same
        // status and, under the table's key, the same one row, since StockReservedHandler drops the Result (§9.8).
        using SemaphoreSlim suppressed = new(0);
        using MeterListener listener = InboxSuppression.Listen(
            nameof(StockReserved),
            MessagingRegistration.StockEventsQueue,
            suppressed);

        // The saga's copy too, so it has finished before the next test resets.
        using SemaphoreSlim sagaSuppressed = new(0);
        using MeterListener sagaListener = InboxSuppression.Listen(
            nameof(StockReserved),
            MessagingRegistration.FulfilmentSagaQueue,
            sagaSuppressed);

        await PublishStockReservedAsync(orderId, messageId, drain: false);

        (await suppressed.WaitAsync(DeliveryBudget, TestContext.Current.CancellationToken))
            .ShouldBeTrue("this endpoint's inbox has to drop the redelivery, not run it and reject it");
        (await sagaSuppressed.WaitAsync(DeliveryBudget, TestContext.Current.CancellationToken))
            .ShouldBeTrue("the saga's queue drops its copy of the redelivery as well");
        (await StatusAsync(orderId)).ShouldBe("AwaitingPayment");
    }

    [Fact]
    public async Task A_confirmation_reaches_the_aggregate_through_the_command_queue()
    {
        // ordering-commands, its mapper and CommandConsumer, and ConfirmOrderHandler.
        Guid orderId = await fixture.SeedOrderAsync(Customer);

        await PublishStockReservedAsync(orderId, Guid.CreateVersion7());
        await EventuallyStatus(orderId, "AwaitingPayment", because: "ConfirmOrder needs a paid-for order");

        await SendAsync(new ConfirmOrder(orderId, "psp-endpoint-1") { HeldAmount = 19.99m });

        // Packed, as the packing step is off and the confirmation packs the order in its own unit of work (ADR-314).
        await EventuallyStatus(
            orderId,
            "Packed",
            because: "the mapper parses the reference into PaymentReference and the handler applies it");
        (await fixture.ScalarAsync<decimal>("SELECT Value = HeldAmount FROM ordering.Orders WHERE Id = {0}", orderId))
            .ShouldBe(19.99m, "what Payments held is what an amendment is judged against (ADR-315)");

        // The published confirmation is the part that can be asserted: one Broker row for §3.2's OrderConfirmed.
        (await fixture.OutboxAsync())
            .Count(r => r.Lane == OutboxLane.Broker &&
                r.MessageType.Contains("OrderConfirmed", StringComparison.Ordinal))
            .ShouldBe(1, "confirming stages §9.3's allow-listed contract on the Broker lane");
        (await fixture.OutboxAsync())
            .Count(r => r.Lane == OutboxLane.Broker &&
                r.MessageType.Contains("OrderPacked", StringComparison.Ordinal))
            .ShouldBe(1, "and the packing's, which Shipping books on");

    }

    [Fact]
    public async Task A_confirmation_states_its_amounts_at_the_currencys_exponent_not_the_columns_scale()
    {
        // ADR-067: Notifications renders the wire's decimal at its own scale, so this producer owns the exponent. The
        // order is read back from decimal(19,4) columns, which is where a four-place scale would come from.
        Guid orderId = await fixture.SeedOrderAsync(Customer);

        await PublishStockReservedAsync(orderId, Guid.CreateVersion7());
        await EventuallyStatus(orderId, "AwaitingPayment", because: "ConfirmOrder needs a paid-for order");

        await SendAsync(new ConfirmOrder(orderId, "psp-endpoint-scale"));
        await EventuallyStatus(orderId, "Packed", because: "the arrange half");

        OutboxMessage confirmed = (await fixture.OutboxAsync())
            .Single(r => r.Lane == OutboxLane.Broker &&
                r.MessageType.Contains("OrderConfirmed", StringComparison.Ordinal));

        using JsonDocument payload = JsonDocument.Parse(confirmed.Payload);
        payload.RootElement.GetProperty(nameof(OrderConfirmed.TotalAmount)).GetRawText().ShouldBe(
            "19.99",
            "the seeded order is in euros, which have two places; a column's four are not the order's");
        payload.RootElement
            .GetProperty(nameof(OrderConfirmed.Lines))[0]
            .GetProperty(nameof(ConfirmedLine.UnitPrice))
            .GetRawText()
            .ShouldBe("19.99");
    }

    [Fact]
    public async Task A_despatch_marks_the_order_shipped_through_the_command_queue()
    {
        Guid orderId = await fixture.SeedOrderAsync(Customer);

        await PublishStockReservedAsync(orderId, Guid.CreateVersion7());
        await EventuallyStatus(orderId, "AwaitingPayment", because: "the arrange half");

        await SendAsync(new ConfirmOrder(orderId, "psp-endpoint-2"));
        await EventuallyStatus(orderId, "Packed", because: "MarkOrderShipped requires it");

        await SendAsync(new MarkOrderShipped(orderId, "TRACK-ENDPOINT-1"));

        await EventuallyStatus(orderId, "Shipped", because: "the last transition the saga asks for");
    }

    [Fact]
    public async Task A_despatch_that_finds_no_saga_ships_the_order_through_the_endpoints_outbox()
    {
        // No OrderPlaced is published, so no instance exists, as after a timeout that finalised it (ADR-401).
        Guid orderId = await fixture.SeedOrderAsync(Customer);
        await PublishStockReservedAsync(orderId, Guid.CreateVersion7());
        await EventuallyStatus(orderId, "AwaitingPayment", because: "the arrange half");
        await SendAsync(new ConfirmOrder(orderId, "psp-endpoint-late"));
        await EventuallyStatus(orderId, "Packed", because: "the arrange half");

        Guid despatch = await PublishDespatchedAsync(orderId, "TRACK-LATE");

        await EventuallyStatus(orderId, "Shipped", because: "a parcel that left is a fact the order must hold");
        await Eventually(
            () => fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM ordering.InboxState " +
                "WHERE MessageId = {0} AND LastSequenceNumber IS NOT NULL",
                despatch),
            expected: 1,
            because: "the command was staged in the endpoint's transaction rather than sent past it (ADR-032)");
        await Eventually(
            async () => (await fixture.InboxAsync()).Count(r => r.Endpoint == MessagingRegistration.CommandsQueue),
            expected: 2,
            because: "the confirmation and the despatch's command, drained before the next reset");
    }

    [Fact]
    public async Task A_packing_reaches_the_aggregate_through_the_command_queue_and_repeats_nothing()
    {
        // ordering-picking-commands, MarkOrderPackedMapper and MarkOrderPackedHandler; the step is off, so the
        // confirmation packed the order and the command finds it so (ADR-314).
        Guid orderId = await fixture.SeedOrderAsync(Customer);
        await PublishStockReservedAsync(orderId, Guid.CreateVersion7());
        await EventuallyStatus(orderId, "AwaitingPayment", because: "the arrange half");
        await SendAsync(new ConfirmOrder(orderId, "psp-endpoint-packed"));
        await EventuallyStatus(orderId, "Packed", because: "the arrange half");

        Guid messageId = await SendAsync(new MarkOrderPacked(orderId));

        await Eventually(
            async () => (await InboxRowsAsync(messageId, MessagingRegistration.PickingCommandsQueue)).Count,
            expected: 1,
            because: "the queue binds the command, so it is consumed rather than skipped");
        (await StatusAsync(orderId)).ShouldBe("Packed");
        (await fixture.OutboxAsync())
            .Count(r => r.Lane == OutboxLane.Broker &&
                r.MessageType.Contains("OrderPacked", StringComparison.Ordinal))
            .ShouldBe(1, "the confirmation staged the one OrderPacked, and the command stages no second");
    }

    [Fact]
    public async Task An_amendment_reaches_the_aggregate_through_the_command_queue_and_stages_one_OrderAmended()
    {
        // ordering-picking-commands, AmendOrderMapper and AmendOrderHandler, and the order's own columns (ADR-319).
        (Guid orderId, Guid lineId) = await SeedConfirmedOrderAsync();
        Guid amendment = Guid.CreateVersion7();

        Guid messageId = await SendAsync(new AmendOrder(orderId, amendment, [new LineQuantity(lineId, 1.95m)]));

        await Eventually(
            async () => (await InboxRowsAsync(messageId, MessagingRegistration.PickingCommandsQueue)).Count,
            expected: 1,
            because: "the queue binds the command, so it is consumed rather than skipped");
        (await LineAsync<decimal>("Quantity", lineId)).ShouldBe(1.95m);
        (await LineAsync<decimal>("OrderedQuantity", lineId)).ShouldBe(2m);
        (await fixture.ScalarAsync<int>("SELECT Value = Revision FROM ordering.Orders WHERE Id = {0}", orderId))
            .ShouldBe(1);
        (await fixture.ScalarAsync<string>("SELECT Value = Amendments FROM ordering.Orders WHERE Id = {0}", orderId))
            .ShouldContain(amendment.ToString());
        (await PublishedAsync("OrderAmended")).ShouldBe(1);
    }

    [Fact]
    public async Task A_replacement_off_the_queue_is_priced_here_and_published_with_the_line_it_replaces()
    {
        (Guid orderId, Guid lineId) = await SeedConfirmedOrderAsync(SubstitutionPolicy.Allow);
        var pears = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            "INSERT INTO ordering.ProductPrices (ProductId, Currency, Amount, IsAvailable, UpdatedAt) " +
            "VALUES ({0}, 'EUR', 3.5, 1, SYSDATETIMEOFFSET())",
            pears);

        Guid messageId = await SendAsync(
            new AmendOrder(orderId, Guid.CreateVersion7(), []) { Added = [new AddedLine(pears, 2m, lineId)] });

        await Eventually(
            async () => (await InboxRowsAsync(messageId, MessagingRegistration.PickingCommandsQueue)).Count,
            expected: 1,
            because: "the command is consumed rather than refused");
        (await LineAsync<decimal>("Quantity", lineId)).ShouldBe(0m);
        (await fixture.ScalarAsync<decimal>(
            "SELECT Value = UnitPriceAmount FROM ordering.OrderLines WHERE ReplacesLineId = {0}",
            lineId))
            .ShouldBe(3.5m);
        (await PublishedAsync("OrderAmended")).ShouldBe(1);
    }

    [Fact]
    public async Task An_order_older_than_its_bound_columns_is_amended_back_up_to_what_was_ordered()
    {
        // A row ADR-315's columns predate reads each from what was ordered, which no amendment moves (ADR-319).
        (Guid orderId, Guid lineId) = await SeedConfirmedOrderAsync();
        await fixture.ExecuteAsync("UPDATE ordering.OrderLines SET UpperBound = NULL WHERE Id = {0}", lineId);
        await fixture.ExecuteAsync(
            "UPDATE ordering.Orders SET AuthorisationAmount = NULL, HeldAmount = NULL WHERE Id = {0}",
            orderId);

        foreach (decimal quantity in new[] { 1.5m, 2m })
        {
            Guid messageId = await SendAsync(
                new AmendOrder(orderId, Guid.CreateVersion7(), [new LineQuantity(lineId, quantity)]));
            await Eventually(
                async () => (await InboxRowsAsync(messageId, MessagingRegistration.PickingCommandsQueue)).Count,
                expected: 1,
                because: "each amendment lands before the next is sent");
        }

        (await LineAsync<decimal>("Quantity", lineId)).ShouldBe(2m, "the bound is not what the last amendment left");
        (await PublishedAsync("OrderAmended")).ShouldBe(2);
    }

    [Fact]
    [UnrecordedRedelivery(typeof(AmendOrder))]
    public async Task An_amendment_redelivered_or_sent_again_under_a_new_id_changes_nothing_and_stages_nothing()
    {
        (Guid orderId, Guid lineId) = await SeedConfirmedOrderAsync();
        AmendOrder first = new(orderId, Guid.CreateVersion7(), [new LineQuantity(lineId, 1.95m)]);
        Guid messageId = await SendAsync(first);
        await RedeliverUnrecordedAsync(first, messageId);

        // A later amendment, then the first one again as a sender's retry would send it, under a new transport id.
        Guid later = await SendAsync(new AmendOrder(orderId, Guid.CreateVersion7(), [new LineQuantity(lineId, 2.05m)]));
        await Eventually(
            async () => (await InboxRowsAsync(later, MessagingRegistration.PickingCommandsQueue)).Count,
            expected: 1,
            because: "the later amendment must land first");
        Guid resent = await SendAsync(first);
        await Eventually(
            async () => (await InboxRowsAsync(resent, MessagingRegistration.PickingCommandsQueue)).Count,
            expected: 1,
            because: "the resend is consumed, and the order keeps the amendment's id");

        (await LineAsync<decimal>("Quantity", lineId)).ShouldBe(2.05m, "a stale repeat would undo the later amendment");
        (await PublishedAsync("OrderAmended")).ShouldBe(2, "one per amendment, none for either repeat");
    }

    [Fact]
    public async Task An_escalation_writes_a_review_row_and_touches_no_aggregate()
    {
        // §9.6's one command that changes no business state: the row appears, and the order does not move.
        Guid orderId = await fixture.SeedOrderAsync(Customer);

        await SendAsync(new FlagOrderForReview(orderId, ReviewReasons.NotDespatched));

        await Eventually(
            () => fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM ordering.OrderReviews
                WHERE OrderId = {0}
                    AND Reason = {1}
                """,
                orderId,
                ReviewReasons.NotDespatched),
            expected: 1,
            because: "the handler writes through IUnitOfWork.ExecuteRawAsync inside the command's own " +
                "transaction (§9.6)");

        (await StatusAsync(orderId)).ShouldBe(
            "AwaitingStock",
            "an escalation is a fact about the process, not about the order");
    }

    [Fact]
    public async Task A_second_escalation_for_one_reason_is_absorbed_rather_than_duplicated()
    {
        // Two escalations for one reason are two sends with two ids, so the conditional insert, not §9.5's inbox,
        // absorbs the second (§9.6).
        Guid orderId = await fixture.SeedOrderAsync(Customer);

        await SendAsync(new FlagOrderForReview(orderId, ReviewReasons.StockNotReleased));
        await Eventually(
            () => ReviewCountAsync(orderId),
            expected: 1,
            because: "the first escalation must land before a second can be absorbed");

        // An old instant, so a repeat that moved RaisedAt to the present would show.
        DateTimeOffset raised = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await fixture.ExecuteAsync(
            "UPDATE ordering.OrderReviews SET RaisedAt = {0} WHERE OrderId = {1}",
            raised,
            orderId);

        Guid second = await SendAsync(new FlagOrderForReview(orderId, ReviewReasons.StockNotReleased));
        await Eventually(
            async () => (await InboxRowsAsync(second, MessagingRegistration.CommandsQueue)).Count,
            expected: 1,
            because: "the inbox row is written once the handler has committed, so the repeat has run");

        (await ReviewCountAsync(orderId)).ShouldBe(1);
        (await fixture.ScalarAsync<DateTimeOffset>(
            "SELECT Value = RaisedAt FROM ordering.OrderReviews WHERE OrderId = {0}",
            orderId)).ShouldBe(
                raised,
                "RaisedAt records when the process first stalled, so a repeat must not insert or move it");
    }

    [Fact]
    public async Task Two_escalations_racing_for_one_reason_both_succeed()
    {
        // The range lock shows only concurrently: without WITH (UPDLOCK, HOLDLOCK) the loser takes a primary key
        // violation. Dispatched in process, since the endpoint's §9.8 retry would absorb the fault.
        Guid orderId = await fixture.SeedOrderAsync(Customer);

        // A gate, so the racers' read-then-write windows overlap rather than serialising behind scope resolution.
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task[] racers = [.. Enumerable.Range(0, 8).Select(_ => DispatchEscalationAsync(orderId, start.Task))];

        start.SetResult();

        await Should.NotThrowAsync(
            () => Task.WhenAll(racers),
            "a concurrent duplicate must be absorbed by the range lock, not surface as a primary key " +
            "violation — without WITH (UPDLOCK, HOLDLOCK) this throws " +
            "\"Violation of PRIMARY KEY constraint 'PK_OrderReviews'\"");

        (await ReviewCountAsync(orderId)).ShouldBe(
            1,
            "and the lock must absorb them rather than deadlock — eight writers, one row");
    }

    private async Task DispatchEscalationAsync(Guid orderId, Task gate)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        // Resolved before the gate, so what is released is the dispatches alone.
        IDispatcher dispatcher = scope.ServiceProvider.GetRequiredService<IDispatcher>();

        await gate;

        await dispatcher.SendAsync(
            new FlagOrderForReviewCommand(orderId, ReviewReasons.NotDespatched),
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_command_this_service_cannot_parse_changes_nothing()
    {
        // §9.8's ContractMappingException path: the claim is only that the aggregate is untouched.
        Guid orderId = await fixture.SeedOrderAsync(Customer);

        FaultedConsumes faults = new();
        using ConnectHandle observing = fixture.Factory.Services.GetRequiredService<IBus>()
            .ConnectConsumeObserver(faults);

        // Undrained: it faults in the mapper, so the filter never writes its row.
        Guid messageId = await SendAsync(new CancelOrder(orderId, "reason_from_a_newer_deployment"), drain: false);

        // The consume's own fault, keyed on this message: another command finishing proves nothing about it.
        Exception fault = await faults.WaitForAsync(messageId, DeliveryBudget, TestContext.Current.CancellationToken);

        fault.ShouldBeOfType<ContractMappingException>("the mapper has to refuse the reason, not default it");
        (await StatusAsync(orderId)).ShouldBe(
            "AwaitingStock",
            "an unmappable reason must not reach Order.Cancel with a defaulted value");
    }

    [Fact]
    [UnrecordedRedelivery(typeof(ConfirmOrder))]
    public async Task A_confirmation_redelivered_without_its_inbox_row_is_refused_and_stages_nothing()
    {
        Guid orderId = await fixture.SeedOrderAsync(Customer);
        await PublishStockReservedAsync(orderId, Guid.CreateVersion7());
        await EventuallyStatus(orderId, "AwaitingPayment", because: "ConfirmOrder needs a paid-for order");

        ConfirmOrder confirm = new(orderId, "psp-unrecorded-1");
        Guid messageId = await SendAsync(confirm);
        await EventuallyStatus(orderId, "Packed", because: "the first run must land");
        int staged = await StagedAsync("OrderConfirmed");

        await RedeliverUnrecordedAsync(confirm, messageId);

        (await StatusAsync(orderId)).ShouldBe("Packed");
        (await StagedAsync("OrderConfirmed")).ShouldBe(
            staged,
            "the aggregate refuses a second confirmation, which is acked, so nothing is staged twice");
    }

    [Fact]
    [UnrecordedRedelivery(typeof(MarkOrderShipped))]
    public async Task A_despatch_redelivered_without_its_inbox_row_is_refused_and_stages_nothing()
    {
        Guid orderId = await fixture.SeedOrderAsync(Customer);
        await PublishStockReservedAsync(orderId, Guid.CreateVersion7());
        await EventuallyStatus(orderId, "AwaitingPayment", because: "the arrange half");
        await SendAsync(new ConfirmOrder(orderId, "psp-unrecorded-2"));
        await EventuallyStatus(orderId, "Packed", because: "MarkOrderShipped requires it");

        MarkOrderShipped shipped = new(orderId, "TRACK-UNRECORDED-1");
        Guid messageId = await SendAsync(shipped);
        await EventuallyStatus(orderId, "Shipped", because: "the first run must land");
        int staged = await StagedAsync("OrderShipped");

        await RedeliverUnrecordedAsync(shipped, messageId);

        (await StatusAsync(orderId)).ShouldBe("Shipped");
        (await StagedAsync("OrderShipped")).ShouldBe(staged, "a Shipped order refuses the second despatch");
    }

    [Fact]
    [UnrecordedRedelivery(typeof(MarkOrderPacked))]
    public async Task A_packing_redelivered_without_its_inbox_row_changes_nothing_and_stages_nothing()
    {
        Guid orderId = await fixture.SeedOrderAsync(Customer);
        await PublishStockReservedAsync(orderId, Guid.CreateVersion7());
        await EventuallyStatus(orderId, "AwaitingPayment", because: "the arrange half");
        await SendAsync(new ConfirmOrder(orderId, "psp-unrecorded-packed"));
        await EventuallyStatus(orderId, "Packed", because: "the arrange half");

        MarkOrderPacked packed = new(orderId);
        Guid messageId = await SendAsync(packed);
        int staged = await StagedAsync("OrderPacked");

        await RedeliverUnrecordedAsync(packed, messageId);

        (await StatusAsync(orderId)).ShouldBe("Packed");
        (await StagedAsync("OrderPacked")).ShouldBe(staged, "a redelivered packing stages no second OrderPacked");
    }

    [Fact]
    [UnrecordedRedelivery(typeof(CancelUnfilledOrder))]
    public async Task An_unfilled_orders_end_redelivered_without_its_inbox_row_stages_no_second_OrderCancelled()
    {
        (Guid orderId, _) = await SeedConfirmedOrderAsync();

        CancelUnfilledOrder unfilled = new(orderId);
        Guid messageId = await SendAsync(unfilled);
        await EventuallyStatus(orderId, "Cancelled", because: "the first run must land");
        int staged = await StagedAsync("OrderCancelled");
        staged.ShouldBeGreaterThan(0, "the first run staged the cancellation");

        await RedeliverUnrecordedAsync(unfilled, messageId);

        (await StatusAsync(orderId)).ShouldBe("Cancelled");
        (await StagedAsync("OrderCancelled")).ShouldBe(staged, "a cancelled order raises nothing for the repeat");
    }

    [Fact]
    [UnrecordedRedelivery(typeof(CancelOrder))]
    public async Task A_cancellation_redelivered_without_its_inbox_row_stages_no_second_OrderCancelled()
    {
        Guid orderId = await fixture.SeedOrderAsync(Customer);

        CancelOrder cancel = new(orderId, CancelReasons.StockTimeout);
        Guid messageId = await SendAsync(cancel);
        await EventuallyStatus(orderId, "Cancelled", because: "the first run must land");
        int staged = await StagedAsync("OrderCancelled");
        staged.ShouldBeGreaterThan(0, "the first run staged the cancellation");

        await RedeliverUnrecordedAsync(cancel, messageId);

        (await StatusAsync(orderId)).ShouldBe("Cancelled");
        (await StagedAsync("OrderCancelled")).ShouldBe(
            staged,
            "Order.Cancel returns on a Cancelled order without raising, so the repeat succeeds and stages nothing");
    }

    [Fact]
    [UnrecordedRedelivery(typeof(FlagOrderForReview))]
    public async Task An_escalation_redelivered_without_its_inbox_row_neither_inserts_nor_moves_its_row()
    {
        Guid orderId = await fixture.SeedOrderAsync(Customer);

        FlagOrderForReview flag = new(orderId, ReviewReasons.NotDespatched);
        Guid messageId = await SendAsync(flag);
        await Eventually(() => ReviewCountAsync(orderId), expected: 1, because: "the first run must land");

        // An old instant, so a repeat that moved RaisedAt to the present would show.
        DateTimeOffset raised = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await fixture.ExecuteAsync(
            "UPDATE ordering.OrderReviews SET RaisedAt = {0} WHERE OrderId = {1}",
            raised,
            orderId);

        await RedeliverUnrecordedAsync(flag, messageId);

        (await ReviewCountAsync(orderId)).ShouldBe(1);
        (await fixture.ScalarAsync<DateTimeOffset>(
            "SELECT Value = RaisedAt FROM ordering.OrderReviews WHERE OrderId = {0}",
            orderId)).ShouldBe(raised, "the conditional insert absorbs the repeat (§9.6)");
    }

    [Fact]
    [UnrecordedRedelivery(typeof(CheckHeldPrices))]
    public async Task An_unchanged_price_is_held_for_longer_and_a_redelivered_check_leaves_the_order_waiting()
    {
        Guid orderId = await SeedUnpaidOrderAsync(current: 100m);
        CheckHeldPrices check = new(orderId, 1);
        Guid messageId = await SendAsync(check);
        await Eventually(
            () => PublishedAsync("OrderPriceHoldExtended"),
            expected: 1,
            because: "the first run must land");
        (await HeldForAsync(orderId)).ShouldBeInRange(13, 15, "a whole window from the check, not from the placing");

        await RedeliverUnrecordedAsync(check, messageId);

        (await StatusAsync(orderId)).ShouldBe("AwaitingPayment");
        (await AttemptAsync(orderId)).ShouldBe(1);
        (await HeldForAsync(orderId)).ShouldBeInRange(13, 15, "the repeat compares again and adds no second window");
    }

    [Fact]
    public async Task A_changed_price_is_said_and_changes_nothing()
    {
        Guid orderId = await SeedUnpaidOrderAsync(current: 80m);

        await SendAsync(new CheckHeldPrices(orderId, 1));

        await Eventually(() => PublishedAsync("OrderPricesMoved"), expected: 1, because: "80 is not the 100 held");
        (await PublishedAsync("OrderPriceHoldExtended")).ShouldBe(0);
        (await fixture.ScalarAsync<decimal>(
            "SELECT Value = UnitPriceAmount FROM ordering.OrderLines WHERE OrderId = {0}",
            orderId)).ShouldBe(100m);
    }

    [Fact]
    [UnrecordedRedelivery(typeof(RepriceOrder))]
    public async Task A_lower_price_is_taken_once_however_often_the_command_arrives()
    {
        Guid orderId = await SeedUnpaidOrderAsync(current: 80m);
        RepriceOrder reprice = new(orderId, 2);
        Guid messageId = await SendAsync(reprice);
        await Eventually(() => PublishedAsync("OrderRepriced"), expected: 1, because: "the first run must land");
        (await fixture.ScalarAsync<decimal>(
            "SELECT Value = UnitPriceAmount FROM ordering.OrderLines WHERE OrderId = {0}",
            orderId)).ShouldBe(80m);

        await RedeliverUnrecordedAsync(reprice, messageId);

        (await AttemptAsync(orderId)).ShouldBe(2);
        (await PublishedAsync("OrderRepriced")).ShouldBe(1, "attempt 2 has begun, so nothing is left to begin");
    }

    [Fact]
    public async Task A_higher_price_is_put_to_the_customer_once_and_the_order_stands()
    {
        Guid orderId = await SeedUnpaidOrderAsync(current: 120m);
        RepriceOrder reprice = new(orderId, 2);
        Guid messageId = await SendAsync(reprice);
        await Eventually(() => PublishedAsync("OrderPriceProposed"), expected: 1, because: "the first run must land");

        await RedeliverUnrecordedAsync(reprice, messageId);

        (await PublishedAsync("OrderPriceProposed")).ShouldBe(1, "the open proposal is the same question");
        (await AttemptAsync(orderId)).ShouldBe(1, "it moves with the customer's yes");
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.OrderPriceProposals WHERE OrderId = {0} AND State = 'Open'",
            orderId)).ShouldBe(1);
    }

    [Fact]
    [UnrecordedRedelivery(typeof(ExpirePriceWait))]
    public async Task The_end_of_an_unanswered_wait_cancels_the_order_once()
    {
        Guid orderId = await SeedUnpaidOrderAsync(current: 120m);
        await SendAsync(new RepriceOrder(orderId, 2));
        await Eventually(() => PublishedAsync("OrderPriceProposed"), expected: 1, because: "the arrange half");
        ExpirePriceWait expire = new(orderId, 1);
        Guid messageId = await SendAsync(expire);
        await EventuallyStatus(orderId, "Cancelled", because: "the first run must land");

        await RedeliverUnrecordedAsync(expire, messageId);

        (await PublishedAsync("OrderPriceProposalClosed")).ShouldBe(1);
        (await PublishedAsync("OrderCancelled")).ShouldBe(1);
        (await fixture.ScalarAsync<string>(
            "SELECT Value = State FROM ordering.OrderPriceProposals WHERE OrderId = {0}",
            orderId)).ShouldBe("Expired");
    }

    [Fact]
    public async Task The_end_of_a_wait_the_customer_answered_leaves_the_order_to_be_paid()
    {
        Guid orderId = await SeedUnpaidOrderAsync(current: 120m);
        await SendAsync(new RepriceOrder(orderId, 2));
        await Eventually(() => PublishedAsync("OrderPriceProposed"), expected: 1, because: "the arrange half");
        await AcceptPriceAsync(orderId);

        Guid messageId = await SendAsync(new ExpirePriceWait(orderId, 1));

        await Eventually(
            async () => (await InboxRowsAsync(messageId, MessagingRegistration.CommandsQueue)).Count,
            expected: 1,
            because: "the command is consumed, and finds attempt 2 begun");
        (await StatusAsync(orderId)).ShouldBe("AwaitingPayment");
        (await PublishedAsync("OrderCancelled")).ShouldBe(0);
    }

    /// <summary>An order for one lamp held at 100.00 until now, whose price is <paramref name="current"/>.</summary>
    private async Task<Guid> SeedUnpaidOrderAsync(decimal current)
    {
        DateTimeOffset placed = DateTimeOffset.UtcNow.AddMinutes(-15);
        ProductId lamp = ProductId.New();
        await fixture.ExecuteAsync(
            "INSERT INTO ordering.ProductPrices (ProductId, Currency, Amount, IsAvailable, UpdatedAt) " +
            "VALUES ({0}, 'EUR', {1}, 1, {2})",
            lamp.Value,
            current,
            placed);
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();

        Order order = Order.Place(
            new CustomerId(Customer),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(lamp, UnitsOfMeasure.Piece, 1m, Money.Of(100m, "EUR"), 0m)],
            "EUR",
            [],
            placed,
            hold: PriceHoldRules.Off with { Enabled = true });
        order.ConfirmStock(placed);
        order.ClearDomainEvents();
        db.Orders.Add(order);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return order.Id.Value;
    }

    private async Task AcceptPriceAsync(Guid orderId)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        Order order = (await scope.ServiceProvider
            .GetRequiredService<IOrderRepository>()
            .GetAsync(new OrderId(orderId), TestContext.Current.CancellationToken))!;
        order.AcceptPrice(order.OpenPriceProposal!.Id, DateTimeOffset.UtcNow);
        order.ClearDomainEvents();
        await scope.ServiceProvider
            .GetRequiredService<OrderingDbContext>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private Task<int> AttemptAsync(Guid orderId) =>
        fixture.ScalarAsync<int>("SELECT Value = PaymentAttempt FROM ordering.Orders WHERE Id = {0}", orderId);

    /// <summary>In whole minutes from now.</summary>
    private Task<int> HeldForAsync(Guid orderId) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = DATEDIFF(SECOND, SYSDATETIMEOFFSET(), PriceHeldUntil) / 60 " +
            "FROM ordering.Orders WHERE Id = {0}",
            orderId);

    /// <summary>Delivers <paramref name="command"/> again under its own id once its inbox row is gone: the
    /// redelivery a crash after the command's commit leaves to the handler (§9.5).</summary>
    private async Task RedeliverUnrecordedAsync<T>(T command, Guid messageId)
        where T : class
    {
        await Eventually(
            async () => (await InboxRowsAsync(messageId, QueueOf<T>())).Count,
            expected: 1,
            because: "the first delivery's row is written once its command has committed");

        await fixture.ForgetInboxAsync(messageId, QueueOf<T>());
        await SendAsync(command, id: messageId);

        await Eventually(
            async () => (await InboxRowsAsync(messageId, QueueOf<T>())).Count,
            expected: 1,
            because: "the row comes back once the second run has returned, refused or not");
    }

    /// <summary>An order walked to <c>Confirmed</c> in process, with the packing step's wait, which the host's
    /// configuration leaves off: two kilograms with a tenth's tolerance, so a bound of 2.2 (ADR-315).</summary>
    private async Task<(Guid OrderId, Guid LineId)> SeedConfirmedOrderAsync(
        SubstitutionPolicy substitution = SubstitutionPolicy.Ask)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();

        Order order = Order.Place(
            new CustomerId(Customer),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), "KGM", 2m, Money.Of(4m, "EUR"), 0.1m)],
            "EUR",
            [],
            DateTimeOffset.UtcNow,
            substitution);
        order.ConfirmStock(DateTimeOffset.UtcNow);
        order.ConfirmPayment(PaymentReference.Of("psp-endpoint-amended"), DateTimeOffset.UtcNow);
        order.ClearDomainEvents();

        db.Orders.Add(order);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return (order.Id.Value, order.Lines.Single().Id.Value);
    }

    private Task<T> LineAsync<T>(string column, Guid lineId) =>
        fixture.ScalarAsync<T>($"SELECT Value = {column} FROM ordering.OrderLines WHERE Id = {{0}}", lineId);

    /// <summary>The broker lane alone, since the summary's projection stages the domain event beside it.</summary>
    private async Task<int> PublishedAsync(string type) =>
        (await fixture.OutboxAsync()).Count(r =>
            r.Lane == OutboxLane.Broker && r.MessageType.Contains(type, StringComparison.Ordinal));

    private async Task<int> StagedAsync(string type) =>
        (await fixture.OutboxAsync()).Count(r => r.MessageType.Contains(type, StringComparison.Ordinal));

    /// <summary>The exception each faulted consume ended with, by the message it was consuming.</summary>
    private sealed class FaultedConsumes : IConsumeObserver
    {
        private readonly ConcurrentDictionary<Guid, Exception> _faults = new();

        public Task PreConsume<T>(ConsumeContext<T> context)
            where T : class => Task.CompletedTask;

        public Task PostConsume<T>(ConsumeContext<T> context)
            where T : class => Task.CompletedTask;

        public Task ConsumeFault<T>(ConsumeContext<T> context, Exception exception)
            where T : class
        {
            if (context.MessageId is Guid messageId)
                _faults[messageId] = exception;

            return Task.CompletedTask;
        }

        public async Task<Exception> WaitForAsync(Guid messageId, TimeSpan budget, CancellationToken ct)
        {
            DateTimeOffset deadline = DateTimeOffset.UtcNow + budget;

            while (DateTimeOffset.UtcNow < deadline)
            {
                if (_faults.TryGetValue(messageId, out Exception? fault))
                    return fault;

                await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
            }

            throw new TimeoutException($"Message {messageId} did not fault in its consume within {budget}.");
        }
    }

    private Task<int> ReviewCountAsync(Guid orderId) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.OrderReviews WHERE OrderId = {0}",
            orderId);

    private Task<int> ReviewCountAsync(Guid orderId, string reason) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.OrderReviews WHERE OrderId = {0} AND Reason = {1}",
            orderId,
            reason);

    /// <summary>Publishes as Receipts would, to the type's exchange.</summary>
    private async Task PublishReceiptFailedAsync(Guid orderId)
    {
        ReceiptFailed failed = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId,
            ReceiptId = Guid.CreateVersion7(),
            Kind = ReceiptKinds.Sale,
            Outcome = ReceiptOutcomes.Refused
        };

        _published.Add((failed.MessageId, MessagingRegistration.CommandsQueue));

        await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(
                failed,
                c =>
                {
                    c.MessageId = failed.MessageId;
                    c.CorrelationId = failed.CorrelationId;
                },
                TestContext.Current.CancellationToken);
    }

    /// <summary>Publishes as Payments would, to the type's exchange.</summary>
    private async Task PublishRefundFailedAsync(Guid orderId)
    {
        PaymentRefundFailed failed = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId,
            RefundId = Guid.CreateVersion7(),
            Reason = "refund_window_closed"
        };

        _published.Add((failed.MessageId, MessagingRegistration.CommandsQueue));

        await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(
                failed,
                c =>
                {
                    c.MessageId = failed.MessageId;
                    c.CorrelationId = failed.CorrelationId;
                },
                TestContext.Current.CancellationToken);
    }

    /// <summary>Publishes as Payments would, to the type's exchange.</summary>
    private async Task PublishCaptureFailedAsync(Guid orderId)
    {
        PaymentCaptureFailed failed = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId,
            Reason = "capture_expired"
        };

        _published.Add((failed.MessageId, MessagingRegistration.CommandsQueue));

        await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(
                failed,
                c =>
                {
                    c.MessageId = failed.MessageId;
                    c.CorrelationId = failed.CorrelationId;
                },
                TestContext.Current.CancellationToken);
    }

    /// <summary>Publishes as Payments would, to the type's exchange.</summary>
    private async Task PublishLatePaymentAsync(Guid orderId)
    {
        PaymentReportedAfterCancellation late = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId,
            Reference = "psp_late"
        };

        _published.Add((late.MessageId, MessagingRegistration.CommandsQueue));

        await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(
                late,
                c =>
                {
                    c.MessageId = late.MessageId;
                    c.CorrelationId = late.CorrelationId;
                },
                TestContext.Current.CancellationToken);
    }

    private async Task<string> StatusAsync(Guid orderId) =>
        await fixture.ScalarAsync<string>(
            "SELECT Value = Status FROM ordering.Orders WHERE Id = {0}",
            orderId);

    private async Task EventuallyStatus(Guid orderId, string expected, string because)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + DeliveryBudget;
        string actual = "";

        while (DateTimeOffset.UtcNow < deadline)
        {
            actual = await StatusAsync(orderId);

            if (actual == expected)
                return;

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        actual.ShouldBe(expected, because);
    }

    /// <summary>Publishes as Inventory would; <paramref name="drain"/> is false for a dropped duplicate.</summary>
    private async Task PublishStockReservedAsync(
        Guid orderId,
        Guid messageId,
        bool drain = true,
        IReadOnlyList<ReservedLine>? lines = null)
    {
        StockReserved reserved = new()
        {
            MessageId = messageId,
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId,
            Lines = lines
        };

        if (drain)
        {
            // Both readers of StockReserved record it: the consumer's queue and the saga's.
            _published.Add((messageId, MessagingRegistration.StockEventsQueue));
            _published.Add((messageId, MessagingRegistration.FulfilmentSagaQueue));
        }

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

    /// <summary>The queue a command's sender addresses: a picking service's have one of their own (ADR-338).
    /// </summary>
    private static string QueueOf<T>() =>
        typeof(T) == typeof(AmendOrder) ||
        typeof(T) == typeof(MarkOrderPacked) ||
        typeof(T) == typeof(CancelUnfilledOrder)
            ? MessagingRegistration.PickingCommandsQueue
            : MessagingRegistration.CommandsQueue;

    /// <summary>Sends to the command's queue by address, as §9.6's saga and a picking service do.</summary>
    /// <param name="drain">False only where the mapper throws, so the inbox row is never written.</param>
    /// <param name="id">An earlier delivery's id, for a redelivery; a fresh one otherwise.</param>
    private async Task<Guid> SendAsync<T>(T command, bool drain = true, Guid? id = null)
        where T : class
    {
        ISendEndpoint endpoint = await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .GetSendEndpoint(new Uri($"queue:{QueueOf<T>()}"));

        Guid messageId = id ?? Guid.CreateVersion7();

        if (drain)
            _published.Add((messageId, QueueOf<T>()));

        await endpoint.Send(command, c => c.MessageId = messageId, TestContext.Current.CancellationToken);

        return messageId;
    }

    /// <summary>Publishes a despatch as Shipping would; the saga's queue alone consumes it here.</summary>
    private async Task<Guid> PublishDespatchedAsync(Guid orderId, string tracking)
    {
        ShipmentDispatched despatched = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId,
            TrackingNumber = tracking
        };
        _published.Add((despatched.MessageId, MessagingRegistration.FulfilmentSagaQueue));

        await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(
                despatched,
                c =>
                {
                    c.MessageId = despatched.MessageId;
                    c.CorrelationId = despatched.CorrelationId;
                },
                TestContext.Current.CancellationToken);

        return despatched.MessageId;
    }

    private async Task<IReadOnlyList<InboxMessage>> InboxRowsAsync(Guid messageId, string endpoint) =>
        [.. (await fixture.InboxAsync()).Where(r => r.MessageId == messageId && r.Endpoint == endpoint)];

    private static async Task Eventually(Func<Task<int>> read, int expected, string because)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + DeliveryBudget;
        int actual = 0;

        while (DateTimeOffset.UtcNow < deadline)
        {
            actual = await read();

            if (actual == expected)
                return;

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        actual.ShouldBe(expected, because);
    }
}
