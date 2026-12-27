using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Notifications.ApplyNotification;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Notifications;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Payments.Domain.Refunds.Events;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-241: what a reported event does to the intent, by its status, and that it does it once.</summary>
public class ApplyNotificationHandlerTests
{
    private const string Reference = "psp_1";

    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static readonly PaymentAction Redirect =
        new(PaymentAction.Redirect, "https://pay.invalid/1", Now.AddMinutes(15));

    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;
    private readonly RecordingNotificationLog _log;
    private readonly RecordingRefunds _refunds;
    private readonly ErrorLogger _errors = new();

    public ApplyNotificationHandlerTests()
    {
        _intents = new RecordingIntents(_orders);
        _log = new RecordingNotificationLog(_orders);
        _refunds = new RecordingRefunds(_orders);
    }

    [Fact]
    public async Task A_pending_intent_is_authorised_by_its_notification()
    {
        PaymentIntent intent = Waiting();

        (await Apply(Reported(ProviderNotification.Authorised))).ShouldBe(NotificationVerdict.Taken);

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
        intent.Action.ShouldBeNull();
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentAuthorisedDomainEvent(intent.Order, Reference, 42.10m, "EUR", Now));
        Row().Outcome.ShouldBe(NotificationOutcomes.Applied);
    }

    [Fact]
    public async Task A_pending_intent_is_captured_by_a_one_step_channels_notification_once()
    {
        PaymentIntent intent = Waiting();

        await Apply(Reported(ProviderNotification.Captured));

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.CapturedAmount.ShouldBe(42.10m);
        intent.Action.ShouldBeNull();
        intent.DomainEvents.Select(e => e.GetType())
            .ShouldBe([typeof(PaymentAuthorisedDomainEvent), typeof(PaymentCapturedDomainEvent)]);
        Row().Outcome.ShouldBe(NotificationOutcomes.Applied);

        intent.ClearDomainEvents();
        await Apply(Reported(ProviderNotification.Captured, eventId: "evt_again"));

        intent.DomainEvents.ShouldBeEmpty();
        _log.Rows[1].Outcome.ShouldBe(NotificationOutcomes.Repeat);
    }

    [Theory]
    [InlineData(42.10, 0)]
    [InlineData(40.00, 1)]
    public async Task A_margin_taken_in_one_step_is_logged_for_a_person(decimal total, int errors)
    {
        // ADR-387: only a channel that states it holds is asked for more than the order's total.
        PaymentIntent intent = Waiting();
        _orders.Record = Placed(intent, cancelledAt: null) with { TotalAmount = total };

        await Apply(Reported(ProviderNotification.Captured));

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        _errors.Errors.Count.ShouldBe(errors);
    }

    [Fact]
    public async Task A_pending_intent_is_declined_with_the_reported_reason()
    {
        PaymentIntent intent = Waiting();

        await Apply(Reported(ProviderNotification.Declined, reason: "insufficient_funds"));

        intent.Status.ShouldBe(PaymentIntentStatus.Declined);
        intent.DeclineReason.ShouldBe("insufficient_funds");
        intent.Action.ShouldBeNull();
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentDeclinedDomainEvent(intent.Order, "insufficient_funds", Now));
        Row().Outcome.ShouldBe(NotificationOutcomes.Applied);
    }

    [Fact]
    public async Task A_decline_with_no_reason_records_the_services_own()
    {
        PaymentIntent intent = Waiting();

        await Apply(Reported(ProviderNotification.Declined));

        intent.DeclineReason.ShouldBe(DeclineReasons.DeclinedByProvider);
    }

    [Theory]
    [InlineData(42.11, "EUR")]
    [InlineData(42.10, "USD")]
    [InlineData(42.10, "ZZZ")]
    public async Task An_authorisation_for_other_money_is_logged_and_not_applied(decimal amount, string currency)
    {
        PaymentIntent intent = Waiting();

        await Apply(Reported(ProviderNotification.Authorised, amount: amount, currency: currency));

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
        intent.DomainEvents.ShouldBeEmpty();
        Row().Outcome.ShouldBe(NotificationOutcomes.Mismatch);
    }

    [Fact]
    public async Task A_verdict_already_recorded_is_a_repeat()
    {
        PaymentIntent authorised = Waiting();
        authorised.Authorise(Reference, Now.AddSeconds(-1));
        authorised.ClearDomainEvents();

        await Apply(Reported(ProviderNotification.Authorised));

        authorised.DomainEvents.ShouldBeEmpty();
        Row().Outcome.ShouldBe(NotificationOutcomes.Repeat);
    }

    [Fact]
    public async Task A_decline_reported_for_a_declined_or_a_cancelled_intent_is_a_repeat()
    {
        PaymentIntent declined = Waiting();
        declined.Decline("card_declined", Now.AddSeconds(-1));
        declined.ClearDomainEvents();

        await Apply(Reported(ProviderNotification.Declined));
        Row().Outcome.ShouldBe(NotificationOutcomes.Repeat);

        PaymentIntent cancelled = Cancelled("psp_2");
        await Apply(Reported(ProviderNotification.Declined, eventId: "evt_2", reference: "psp_2"));

        _log.Rows[1].Outcome.ShouldBe(NotificationOutcomes.Repeat);
        declined.DomainEvents.ShouldBeEmpty();
        cancelled.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_verdict_that_contradicts_the_recorded_one_is_a_conflict()
    {
        PaymentIntent authorised = Waiting();
        authorised.Authorise(Reference, Now.AddSeconds(-1));
        authorised.ClearDomainEvents();

        await Apply(Reported(ProviderNotification.Declined));

        authorised.Status.ShouldBe(PaymentIntentStatus.Authorised);
        authorised.DomainEvents.ShouldBeEmpty();
        Row().Outcome.ShouldBe(NotificationOutcomes.Conflict);

        PaymentIntent declined = Waiting("psp_2");
        declined.Decline("card_declined", Now.AddSeconds(-1));
        declined.ClearDomainEvents();

        await Apply(Reported(ProviderNotification.Authorised, eventId: "evt_2", reference: "psp_2"));

        declined.Status.ShouldBe(PaymentIntentStatus.Declined);
        declined.DomainEvents.ShouldBeEmpty();
        _log.Rows[1].Outcome.ShouldBe(NotificationOutcomes.Conflict);
    }

    [Theory]
    [InlineData(ProviderNotification.Authorised)]
    [InlineData(ProviderNotification.Captured)]
    public async Task A_payment_reported_for_a_cancelled_intent_is_flagged_and_logged_late(string kind)
    {
        PaymentIntent cancelled = Cancelled();

        await Apply(Reported(kind));

        cancelled.Status.ShouldBe(PaymentIntentStatus.Cancelled);
        cancelled.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentReportedAfterCancellationDomainEvent(cancelled.Order, Reference, Now));
        Row().Outcome.ShouldBe(NotificationOutcomes.Late);
    }

    [Fact]
    public async Task A_capture_of_an_authorisation_the_cancellation_voided_is_flagged_and_logged_late()
    {
        PaymentIntent voided = Authorised();
        CancelOrder(voided);

        await Apply(Reported(ProviderNotification.Captured));

        voided.Status.ShouldBe(PaymentIntentStatus.Authorised);
        voided.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentReportedAfterCancellationDomainEvent(voided.Order, Reference, Now));
        Row().Outcome.ShouldBe(NotificationOutcomes.Late);
    }

    [Fact]
    public async Task The_authorisation_the_void_undid_reported_again_is_a_repeat()
    {
        PaymentIntent voided = Authorised();
        CancelOrder(voided);

        await Apply(Reported(ProviderNotification.Authorised));

        voided.DomainEvents.ShouldBeEmpty();
        Row().Outcome.ShouldBe(NotificationOutcomes.Repeat);
    }

    [Fact]
    public async Task A_capture_of_an_authorisation_its_order_still_wants_is_applied_and_logged()
    {
        // ADR-257: a capture this service did not ask for, or whose own unit did not commit, is still the fact.
        PaymentIntent authorised = Authorised();
        _orders.Record = Placed(authorised, cancelledAt: null);

        await Apply(Reported(ProviderNotification.Captured));

        authorised.Status.ShouldBe(PaymentIntentStatus.Captured);
        authorised.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentCapturedDomainEvent>();
        Row().Outcome.ShouldBe(NotificationOutcomes.Applied);
    }

    [Fact]
    public async Task A_capture_reported_twice_under_two_event_ids_is_applied_once()
    {
        PaymentIntent authorised = Authorised();
        _orders.Record = Placed(authorised, cancelledAt: null);

        await Apply(Reported(ProviderNotification.Captured));
        authorised.ClearDomainEvents();
        await Apply(Reported(ProviderNotification.Captured) with { EventId = "evt_again" });

        authorised.DomainEvents.ShouldBeEmpty();
        _log.Rows[1].Outcome.ShouldBe(NotificationOutcomes.Repeat);
    }

    [Fact]
    public async Task The_amended_total_collected_on_delivery_is_no_shortfall()
    {
        // ADR-323: the order came to less after its payment was confirmed due, and the record holds what it came to.
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(OrderId.New()),
            42.10m,
            "EUR",
            "default",
            Now.AddMinutes(-1));
        intent.ConfirmOnDelivery(Reference, Now.AddMinutes(-1)).ShouldBeTrue();
        intent.ClearDomainEvents();
        _intents.Seed(intent);
        _orders.Record = Placed(intent, cancelledAt: null) with { TotalAmount = 30m, Revision = 2 };

        await Apply(Reported(ProviderNotification.Captured, amount: 30m));

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.CaptureFailedAt.ShouldBeNull();
        intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentCapturedDomainEvent>();
        Row().Outcome.ShouldBe(NotificationOutcomes.Applied);
        _errors.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task Money_collected_on_delivery_above_the_amended_total_is_kept_and_logged_for_a_person()
    {
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(OrderId.New()),
            42.10m,
            "EUR",
            "default",
            Now.AddMinutes(-1));
        intent.ConfirmOnDelivery(Reference, Now.AddMinutes(-1)).ShouldBeTrue();
        intent.ClearDomainEvents();
        _intents.Seed(intent);
        _orders.Record = Placed(intent, cancelledAt: null) with { TotalAmount = 30m, Revision = 2 };

        await Apply(Reported(ProviderNotification.Captured, amount: 42.10m));

        intent.CapturedAmount.ShouldBe(42.10m);
        Row().Outcome.ShouldBe(NotificationOutcomes.Applied);
        _errors.Errors.ShouldHaveSingleItem().ShouldContain(intent.Order.Value.ToString());
    }

    [Fact]
    public async Task What_is_due_on_delivery_counts_a_supplement_for_what_an_amendment_left_of_it()
    {
        OrderId order = OrderId.New();
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(order),
            42.10m,
            "EUR",
            "default",
            Now.AddMinutes(-1));
        intent.ConfirmOnDelivery(Reference, Now.AddMinutes(-1)).ShouldBeTrue();
        intent.ClearDomainEvents();
        _intents.Seed(intent);
        PaymentIntent supplement = PaymentIntent.Authorised(
            new PaymentIntentId(order, 1),
            20m,
            "EUR",
            "default",
            "psp_supplement",
            Now.AddMinutes(-1));
        supplement.Capture(20m, Now.AddMinutes(-1)).ShouldBeTrue();
        _intents.Seed(supplement);
        _orders.Record = Placed(intent, cancelledAt: null) with { TotalAmount = 50m, Revision = 2 };
        await _orders.ApplySupplementAsync(supplement.Id, 1, TestContext.Current.CancellationToken);
        _refunds.Seed(
            Refund.Requested(
                RefundId.New(),
                supplement.Id,
                "psp_supplement",
                10m,
                "EUR",
                DeclineReasons.OrderAmended,
                Now));

        await Apply(Reported(ProviderNotification.Captured, amount: 30m));

        intent.CapturedAmount.ShouldBe(30m);
        intent.CaptureFailureReason.ShouldBe(DeclineReasons.CollectedShort, "40 of the 50 was due");
    }

    [Fact]
    public async Task A_late_payment_delivered_twice_is_flagged_once()
    {
        PaymentIntent cancelled = Cancelled();

        await Apply(Reported(ProviderNotification.Authorised));
        cancelled.ClearDomainEvents();
        await Apply(Reported(ProviderNotification.Authorised));

        cancelled.DomainEvents.ShouldBeEmpty();
        _log.Rows.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(ProviderNotification.RefundSucceeded)]
    [InlineData(ProviderNotification.RefundFailed)]
    public async Task A_refund_this_service_does_not_hold_is_logged_and_changes_nothing(string kind)
    {
        PaymentIntent intent = Waiting();

        await Apply(Reported(kind));

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
        intent.Action.ShouldBe(Redirect);
        intent.DomainEvents.ShouldBeEmpty();
        Row().Outcome.ShouldBe(NotificationOutcomes.Unapplied);
    }

    [Theory]
    [InlineData(ProviderNotification.RefundSucceeded, RefundStatus.Succeeded)]
    [InlineData(ProviderNotification.RefundFailed, RefundStatus.Failed)]
    public async Task A_refund_this_service_asked_for_is_settled_by_its_notification_once(
        string kind,
        RefundStatus settled)
    {
        // ADR-258: the event names the refund, and moves that row and never the intent's status.
        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(OrderId.New()),
            42.10m,
            "EUR",
            "default",
            Reference,
            Now);
        intent.Capture(42.10m, Now).ShouldBeTrue();
        intent.ClearDomainEvents();
        _intents.Seed(intent);
        Refund refund = Refund.Requested(RefundId.New(), intent.Id, Reference, 10m, "EUR", "goodwill", Now);
        intent.AwaitRefund(Now).ShouldBeTrue();
        _refunds.Seed(refund);

        await Apply(Reported(kind, amount: 10m, refund: refund.Id.Value));
        await Apply(Reported(kind, eventId: "evt_2", amount: 10m, refund: refund.Id.Value));

        refund.Status.ShouldBe(settled);
        refund.DomainEvents.ShouldHaveSingleItem().ShouldBeAssignableTo(
            settled == RefundStatus.Succeeded
                ? typeof(PaymentRefundedDomainEvent)
                : typeof(PaymentRefundFailedDomainEvent));
        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.NextCheckAt.ShouldBeNull();
        intent.DomainEvents.ShouldBeEmpty();
        _log.Rows.Select(r => r.Outcome).ShouldBe([NotificationOutcomes.Applied, NotificationOutcomes.Repeat]);
        _refunds.ReadsBeforeLock.ShouldBe(0);
    }

    [Fact]
    public async Task An_event_already_logged_changes_nothing()
    {
        PaymentIntent intent = Waiting();
        await Apply(Reported(ProviderNotification.Declined, reason: "card_declined"));
        intent.ClearDomainEvents();

        // The same event id with another verdict: the id is what was taken, not the body.
        (await Apply(Reported(ProviderNotification.Authorised))).ShouldBe(NotificationVerdict.Taken);

        intent.Status.ShouldBe(PaymentIntentStatus.Declined);
        intent.DomainEvents.ShouldBeEmpty();
        _log.Rows.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task An_unknown_reference_writes_no_row_and_takes_no_lock()
    {
        Waiting();

        (await Apply(Reported(ProviderNotification.Authorised, reference: "psp_unknown")))
            .ShouldBe(NotificationVerdict.UnknownReference);

        _log.Rows.ShouldBeEmpty();
        _orders.LockCalls.ShouldBe(0);
    }

    [Fact]
    public async Task A_reference_under_another_channel_is_unknown()
    {
        Waiting();

        (await Apply(Reported(ProviderNotification.Authorised), channel: "second"))
            .ShouldBe(NotificationVerdict.UnknownReference);
    }

    [Fact]
    public async Task The_log_and_the_intent_are_read_after_the_lock_is_taken()
    {
        Waiting();

        await Apply(Reported(ProviderNotification.Authorised));

        _orders.LockCalls.ShouldBe(1);
        _log.AskedBeforeLock.ShouldBe(0);
        _intents.GetCallsBeforeLock.ShouldBe(0);
    }

    [Fact]
    public async Task The_row_records_what_was_reported_and_when_it_was_taken()
    {
        PaymentIntent intent = Waiting();
        ProviderNotification reported = Reported(ProviderNotification.Authorised);

        await Apply(reported);

        PaymentNotification row = Row();
        row.Channel.ShouldBe("default");
        row.EventId.ShouldBe("evt_1");
        row.OrderId.ShouldBe(intent.Order);
        row.Reference.ShouldBe(Reference);
        row.Kind.ShouldBe(ProviderNotification.Authorised);
        row.Amount.ShouldBe(42.10m);
        row.Currency.ShouldBe("EUR");
        row.OccurredAt.ShouldBe(reported.OccurredAt);
        row.ReceivedAt.ShouldBe(Now);
    }

    private PaymentNotification Row() => _log.Rows[0];

    private async Task<NotificationVerdict> Apply(ProviderNotification reported, string channel = "default")
    {
        Result<NotificationVerdict> result = await new ApplyNotificationHandler(
                _orders,
                _intents,
                _log,
                _refunds,
                new FixedClock(Now),
                _errors)
            .HandleAsync(new ApplyNotificationCommand(channel, reported), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        return result.Value;
    }

    private static ProviderNotification Reported(
        string kind,
        string eventId = "evt_1",
        string reference = Reference,
        decimal amount = 42.10m,
        string currency = "EUR",
        string? reason = null,
        Guid? refund = null) =>
        new(
            eventId,
            reference,
            kind,
            amount,
            currency,
            Now.AddSeconds(-5),
            kind is ProviderNotification.RefundSucceeded or ProviderNotification.RefundFailed
                ? refund ?? Guid.CreateVersion7()
                : null,
            reason);

    private PaymentIntent Waiting(string reference = Reference)
    {
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(OrderId.New()),
            42.10m,
            "EUR",
            "default",
            Now.AddMinutes(-1));
        intent.RequireAction(reference, Redirect, Now.AddMinutes(-1));
        intent.ClearDomainEvents();
        _intents.Seed(intent);
        return intent;
    }

    private PaymentIntent Authorised(string reference = Reference)
    {
        PaymentIntent intent = Waiting(reference);
        intent.Authorise(reference, Now.AddSeconds(-2));
        intent.ClearDomainEvents();
        return intent;
    }

    // As RecordOrderCancelledHandler leaves an authorised intent: the order stamped, the intent unchanged.
    private void CancelOrder(PaymentIntent intent) =>
        _orders.Record = Placed(intent, cancelledAt: Now.AddSeconds(-1));

    private static PaymentOrderRecord Placed(PaymentIntent intent, DateTimeOffset? cancelledAt) =>
        new(intent.Order, Guid.NewGuid(), 42.10m, "EUR", Now.AddMinutes(-5), cancelledAt);

    private PaymentIntent Cancelled(string reference = Reference)
    {
        PaymentIntent intent = Waiting(reference);
        intent.Cancel(Now.AddSeconds(-1));
        intent.ClearDomainEvents();
        return intent;
    }

    private sealed class ErrorLogger : ILogger<ApplyNotificationHandler>
    {
        public List<string> Errors { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error)
                Errors.Add(formatter(state, exception));
        }
    }
}
