using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Receipts.V1;
using Common.Contracts.Shipping.V1;
using Notifications.Application.Intake;
using Notifications.Application.Privacy;
using Notifications.Application.Rendering;
using Shouldly;
using Xunit;

namespace Notifications.Application.Tests;

/// <summary>
/// Each of §3.2's handlers maps its contract to the command and nothing else: commands built by hand would
/// pass a handler that read the wrong member, of which three are Guids.
/// </summary>
public class IntakeMappingTests
{
    private static readonly DateTimeOffset At = new(2026, 10, 2, 9, 0, 0, TimeSpan.Zero);

    private readonly RecordingDispatcher _dispatcher = new();

    [Fact]
    public async Task OrderPlaced_owes_order_placed_with_its_total_and_names_the_customer()
    {
        OrderPlaced placed = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = At,
            OrderId = Guid.CreateVersion7(),
            CustomerId = Guid.CreateVersion7(),
            TotalAmount = 99.5m,
            AuthorisationAmount = 120m,
            Currency = "GBP",
            Lines = [],
            ErasedUnder = []
        };

        await new OrderPlacedHandler(Intake()).HandleAsync(placed, TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(
            new RecordNotificationCommand(
                placed.MessageId,
                placed.CorrelationId,
                TemplateKeys.OrderPlaced,
                new NotificationParameters
                {
                    OrderId = placed.OrderId,
                    OccurredAt = At,
                    Amount = 99.5m,
                    Currency = "GBP"
                },
                new OrderFact(placed.CustomerId, Cancellation: null, placed.ErasedUnder)));
    }

    [Fact]
    public async Task OrderConfirmed_owes_order_confirmed_with_its_total_and_names_the_customer()
    {
        OrderConfirmed confirmed = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = At,
            OrderId = Guid.CreateVersion7(),
            CustomerId = Guid.CreateVersion7(),
            TotalAmount = 99.5m,
            Currency = "GBP",
            Lines = [],
            ErasedUnder = []
        };

        await new OrderConfirmedHandler(Intake()).HandleAsync(confirmed, TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(
            new RecordNotificationCommand(
                confirmed.MessageId,
                confirmed.CorrelationId,
                TemplateKeys.OrderConfirmed,
                new NotificationParameters
                {
                    OrderId = confirmed.OrderId,
                    OccurredAt = At,
                    Amount = 99.5m,
                    Currency = "GBP"
                },
                new OrderFact(confirmed.CustomerId, Cancellation: null, confirmed.ErasedUnder)));
    }

    [Fact]
    public async Task OrderCancelled_owes_order_cancelled_and_carries_its_reason_and_origin_to_the_record()
    {
        OrderCancelled cancelled = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = At,
            OrderId = Guid.CreateVersion7(),
            CustomerId = Guid.CreateVersion7(),
            Reason = CancelReasons.StockTimeout,
            Origin = CancelOrigins.Workflow
        };

        await new OrderCancelledHandler(Intake()).HandleAsync(cancelled, TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(
            new RecordNotificationCommand(
                cancelled.MessageId,
                cancelled.CorrelationId,
                TemplateKeys.OrderCancelled,
                new NotificationParameters
                {
                    OrderId = cancelled.OrderId,
                    OccurredAt = At,
                    CancelReason = CancelReasons.StockTimeout
                },
                new OrderFact(
                    cancelled.CustomerId,
                    new OrderCancellation(CancelReasons.StockTimeout, CancelOrigins.Workflow, At))));
    }

    [Fact]
    public async Task PaymentDeclined_owes_payment_declined_and_never_reads_the_provider_s_reason()
    {
        PaymentDeclined declined = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = At,
            OrderId = Guid.CreateVersion7(),
            Reason = "do_not_honour_51"
        };

        await new PaymentDeclinedHandler(_dispatcher).HandleAsync(declined, TestContext.Current.CancellationToken);

        RecordNotificationCommand sent =
            _dispatcher.Sent.ShouldHaveSingleItem().ShouldBeOfType<RecordNotificationCommand>();
        sent.ShouldBe(
            new RecordNotificationCommand(
                declined.MessageId,
                declined.CorrelationId,
                TemplateKeys.PaymentDeclined,
                new NotificationParameters { OrderId = declined.OrderId, OccurredAt = At },
                Order: null));

        // ADR-049: a provider's code is no message for a customer, and nothing here may branch on it.
        ParametersFormat.Write(sent.Parameters).ShouldNotContain("do_not_honour_51");
    }

    [Fact]
    public async Task PaymentRefunded_owes_payment_refunded_with_its_amount()
    {
        PaymentRefunded refunded = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = At,
            OrderId = Guid.CreateVersion7(),
            Reference = "pay_ref_1",
            Amount = 10.125m,
            Currency = "KWD"
        };

        await new PaymentRefundedHandler(_dispatcher).HandleAsync(refunded, TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(
            new RecordNotificationCommand(
                refunded.MessageId,
                refunded.CorrelationId,
                TemplateKeys.PaymentRefunded,
                new NotificationParameters
                {
                    OrderId = refunded.OrderId,
                    OccurredAt = At,
                    Amount = 10.125m,
                    Currency = "KWD"
                },
                Order: null));
    }

    [Fact]
    public async Task Two_refunds_of_one_order_owe_a_notice_each_for_its_own_amount()
    {
        // ADR-258: PaymentRefunded comes once a refund, and a notice is keyed by its message, never its order.
        Guid order = Guid.CreateVersion7();
        PaymentRefunded first = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = At,
            OrderId = order,
            RefundId = Guid.CreateVersion7(),
            Reference = "pay_ref_1",
            Amount = 10m,
            Currency = "EUR"
        };
        PaymentRefunded second = first with
        {
            MessageId = Guid.CreateVersion7(),
            RefundId = Guid.CreateVersion7(),
            Amount = 5.25m
        };

        PaymentRefundedHandler handler = new(_dispatcher);
        await handler.HandleAsync(first, TestContext.Current.CancellationToken);
        await handler.HandleAsync(second, TestContext.Current.CancellationToken);

        RecordNotificationCommand[] owed = [.. _dispatcher.Sent.Cast<RecordNotificationCommand>()];
        owed.Select(c => c.EventId).ShouldBe([first.MessageId, second.MessageId]);
        owed.Select(c => c.Parameters.Amount).ShouldBe([10m, 5.25m]);
    }

    [Fact]
    public async Task ShipmentDispatched_owes_shipment_dispatched_with_its_tracking_number()
    {
        ShipmentDispatched dispatched = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = At,
            OrderId = Guid.CreateVersion7(),
            TrackingNumber = "TRK-1"
        };

        await new ShipmentDispatchedHandler(_dispatcher).HandleAsync(dispatched, TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(
            new RecordNotificationCommand(
                dispatched.MessageId,
                dispatched.CorrelationId,
                TemplateKeys.ShipmentDispatched,
                new NotificationParameters { OrderId = dispatched.OrderId, OccurredAt = At, TrackingNumber = "TRK-1" },
                Order: null));
    }

    [Fact]
    public async Task ShipmentDelivered_owes_shipment_delivered_with_its_tracking_number()
    {
        ShipmentDelivered delivered = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = At,
            OrderId = Guid.CreateVersion7(),
            TrackingNumber = "TRK-2"
        };

        await new ShipmentDeliveredHandler(_dispatcher).HandleAsync(delivered, TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(
            new RecordNotificationCommand(
                delivered.MessageId,
                delivered.CorrelationId,
                TemplateKeys.ShipmentDelivered,
                new NotificationParameters { OrderId = delivered.OrderId, OccurredAt = At, TrackingNumber = "TRK-2" },
                Order: null));
    }

    [Theory]
    [InlineData(ReceiptKinds.Sale)]
    [InlineData(ReceiptKinds.Refund)]
    public async Task ReceiptIssued_owes_receipt_issued_and_names_the_order_alone(string kind)
    {
        ReceiptIssued issued = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = At,
            OrderId = Guid.CreateVersion7(),
            ReceiptId = Guid.CreateVersion7(),
            Kind = kind
        };

        await new ReceiptIssuedHandler(_dispatcher).HandleAsync(issued, TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(
            new RecordNotificationCommand(
                issued.MessageId,
                issued.CorrelationId,
                TemplateKeys.ReceiptIssued,
                new NotificationParameters { OrderId = issued.OrderId, OccurredAt = At },
                Order: null));
    }

    [Fact]
    public async Task OrderPacked_above_revision_zero_owes_order_packed_with_its_final_total()
    {
        OrderPacked packed = Packed(revision: 2);

        await new OrderPackedHandler(_dispatcher).HandleAsync(packed, TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(
            new RecordNotificationCommand(
                packed.MessageId,
                packed.CorrelationId,
                TemplateKeys.OrderPacked,
                new NotificationParameters
                {
                    OrderId = packed.OrderId,
                    OccurredAt = At,
                    Amount = 87.25m,
                    Currency = "GBP"
                },
                Order: null));
    }

    [Fact]
    public async Task OrderAmendmentProposed_owes_its_notice_with_the_total_the_order_would_come_to()
    {
        OrderAmendmentProposed proposed = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = At,
            OrderId = Guid.CreateVersion7(),
            ProposalId = Guid.CreateVersion7(),
            TotalAmount = 91.40m,
            HeldAmount = 100m,
            Currency = "GBP",
            ExpiresAt = At.AddMinutes(5),
            Lines = []
        };

        await new OrderAmendmentProposedHandler(_dispatcher)
            .HandleAsync(proposed, TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(
            new RecordNotificationCommand(
                proposed.MessageId,
                proposed.CorrelationId,
                TemplateKeys.OrderAmendmentProposed,
                new NotificationParameters
                {
                    OrderId = proposed.OrderId,
                    OccurredAt = At,
                    Amount = 91.40m,
                    Currency = "GBP"
                },
                Order: null));
    }

    [Fact]
    public async Task OrderPriceProposed_owes_its_notice_with_both_totals_and_the_time_to_answer_by()
    {
        OrderPriceProposed proposed = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = At,
            OrderId = Guid.CreateVersion7(),
            ProposalId = Guid.CreateVersion7(),
            Attempt = 2,
            HeldTotalAmount = 80m,
            TotalAmount = 91.40m,
            HeldAuthorisationAmount = 85m,
            AuthorisationAmount = 95m,
            Currency = "GBP",
            ExpiresAt = At.AddMinutes(30),
            Lines = []
        };

        await new OrderPriceProposedHandler(_dispatcher)
            .HandleAsync(proposed, TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(
            new RecordNotificationCommand(
                proposed.MessageId,
                proposed.CorrelationId,
                TemplateKeys.OrderPriceProposed,
                new NotificationParameters
                {
                    OrderId = proposed.OrderId,
                    OccurredAt = At,
                    PreviousAmount = 80m,
                    Amount = 91.40m,
                    Currency = "GBP",
                    AnswerBy = At.AddMinutes(30)
                },
                Order: null));
    }

    [Fact]
    public async Task OrderRepriced_below_its_previous_total_owes_the_lower_price_s_notice_with_both_totals()
    {
        OrderRepriced repriced = Repriced(total: 70.10m, previous: 80m);

        await new OrderRepricedHandler(_dispatcher).HandleAsync(repriced, TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(
            new RecordNotificationCommand(
                repriced.MessageId,
                repriced.CorrelationId,
                TemplateKeys.OrderPriceLowered,
                new NotificationParameters
                {
                    OrderId = repriced.OrderId,
                    OccurredAt = At,
                    PreviousAmount = 80m,
                    Amount = 70.10m,
                    Currency = "GBP"
                },
                Order: null));
    }

    [Fact]
    public async Task OrderRepriced_owes_nothing_where_the_customer_agreed_to_it_or_it_is_not_known_to_be_lower()
    {
        OrderRepriced[] silent =
        [
            Repriced(total: 70m, previous: 80m) with { ProposalId = Guid.CreateVersion7() },
            Repriced(total: 80m, previous: 80m),
            Repriced(total: 90m, previous: 80m),
            Repriced(total: 70m, previous: null)
        ];

        foreach (OrderRepriced repriced in silent)
            await new OrderRepricedHandler(_dispatcher).HandleAsync(repriced, TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task OrderPacked_at_revision_zero_owes_nothing_as_the_confirmation_stated_the_total()
    {
        await new OrderPackedHandler(_dispatcher)
            .HandleAsync(Packed(revision: 0), TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task RegularPurchasesRunningOut_owes_a_reminder_under_its_own_id_and_names_the_customer()
    {
        RegularPurchasesRunningOut raised = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = At,
            ReminderId = Guid.CreateVersion7(),
            CustomerId = Guid.CreateVersion7(),
            ErasedUnder = [Guid.CreateVersion7()]
        };

        await new RegularPurchasesRunningOutHandler(Intake())
            .HandleAsync(raised, TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(
            new RecordNotificationCommand(
                raised.MessageId,
                raised.CorrelationId,
                TemplateKeys.RunningOut,
                new NotificationParameters { OrderId = raised.ReminderId, OccurredAt = At },
                new OrderFact(raised.CustomerId, Cancellation: null, raised.ErasedUnder)));
    }

    [Fact]
    public void Every_key_has_exactly_one_handler()
    {
        // One each: a handler added without a key, or a key with none, fails here. The erasure
        // handler is outside Intake, since it writes no notice (§11.7).
        Type[] handlers =
        [
            .. typeof(OrderPlacedHandler).Assembly
                .GetTypes()
                .Where(t => t.Namespace == typeof(OrderPlacedHandler).Namespace)
                .Where(t => t.GetInterfaces().Any(i =>
                    i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IIntegrationEventHandler<>)))
        ];

        handlers.Length.ShouldBe(TemplateKeys.Placeholders.Count);
    }

    private static OrderPacked Packed(int revision) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = Guid.CreateVersion7(),
        OccurredAt = At,
        OrderId = Guid.CreateVersion7(),
        Revision = revision,
        TotalAmount = 87.25m,
        Currency = "GBP",
        Lines = [],
        ErasedUnder = []
    };

    private static OrderRepriced Repriced(decimal total, decimal? previous) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = Guid.CreateVersion7(),
        OccurredAt = At,
        OrderId = Guid.CreateVersion7(),
        Attempt = 2,
        TotalAmount = total,
        AuthorisationAmount = total,
        SubtotalAmount = total,
        DiscountAmount = 0m,
        ChargesAmount = 0m,
        TaxAmount = 0m,
        Currency = "GBP",
        PriceHeldUntil = At.AddHours(1),
        Lines = [],
        PreviousTotalAmount = previous
    };

    private ErasedIntake Intake() => new(_dispatcher, new NobodyErased(), TimeProvider.System);

    private sealed class NobodyErased : IErasedSubjects
    {
        public Task<bool> IsErasedAsync(
            Guid subjectId,
            IReadOnlyCollection<Guid> placedAfter,
            DateTimeOffset sourcedAt,
            CancellationToken ct) =>
            Task.FromResult(false);
    }

    private sealed class RecordingDispatcher : IDispatcher
    {
        public List<object> Sent { get; } = [];

        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default)
        {
            Sent.Add(command);
            return Task.FromResult((TResult)(object)Result.Success());
        }

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
