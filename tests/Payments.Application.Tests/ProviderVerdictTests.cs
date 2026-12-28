using Payments.Application.Intents;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Notifications;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>What a provider says about a payment is applied one way, whoever heard it (ADR-241, ADR-252).</summary>
public class ProviderVerdictTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);

    private static ReportedPayment Reported(string kind, decimal amount = 42.10m, string currency = "EUR") =>
        new(kind, amount, currency, null);

    private static PaymentIntent Pending()
    {
        PaymentIntent intent = PaymentIntent.Open(PaymentIntentId.First(OrderId.New()), 42.10m, "EUR", "default", Now);
        PaymentAction action = new(PaymentAction.Redirect, "https://pay.invalid/1", Now.AddHours(1));
        intent.RequireAction("psp_1", action, Now).ShouldBeTrue();
        intent.ClearDomainEvents();
        return intent;
    }

    [Fact]
    public void Money_reported_a_second_time_after_a_cancellation_is_a_repeat()
    {
        PaymentIntent intent = Cancelled();
        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Authorised), true, null, Now);
        intent.ClearDomainEvents();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured), true, null, Now)
            .ShouldBe(NotificationOutcomes.Repeat);
        intent.DomainEvents.ShouldBeEmpty();
    }

    private static PaymentIntent Cancelled()
    {
        PaymentIntent intent = Pending();
        intent.Cancel(Now).ShouldBeTrue();
        intent.ClearDomainEvents();
        return intent;
    }

    private static PaymentIntent Authorised()
    {
        PaymentIntent intent = Pending();
        intent.Authorise("psp_1", Now).ShouldBeTrue();
        intent.ClearDomainEvents();
        return intent;
    }

    [Fact]
    public void An_authorisation_of_a_pending_payment_is_applied()
    {
        PaymentIntent intent = Pending();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Authorised), false, null, Now)
            .ShouldBe(NotificationOutcomes.Applied);

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
        intent.DomainEvents.ShouldHaveSingleItem();
    }

    [Fact]
    public void A_decline_of_a_pending_payment_is_applied_with_its_reason()
    {
        PaymentIntent intent = Pending();

        ReportedPayment declined = new(ProviderNotification.Declined, 0m, "EUR", "card_declined");

        ProviderVerdict.Apply(intent, declined, false, null, Now).ShouldBe(NotificationOutcomes.Applied);

        intent.Status.ShouldBe(PaymentIntentStatus.Declined);
        intent.DeclineReason.ShouldBe("card_declined");
    }

    [Fact]
    public void A_decline_with_no_reason_is_the_providers()
    {
        PaymentIntent intent = Pending();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Declined), false, null, Now);

        intent.DeclineReason.ShouldBe(DeclineReasons.DeclinedByProvider);
    }

    [Theory]
    [InlineData(42.11, "EUR")]
    [InlineData(42.10, "USD")]
    public void An_authorisation_for_other_money_moves_nothing(decimal amount, string currency)
    {
        PaymentIntent intent = Pending();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Authorised, amount, currency), false, null, Now)
            .ShouldBe(NotificationOutcomes.Mismatch);

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void The_verdict_already_recorded_is_a_repeat()
    {
        ProviderVerdict.Apply(Authorised(), Reported(ProviderNotification.Authorised), false, null, Now)
            .ShouldBe(NotificationOutcomes.Repeat);
        ProviderVerdict.Apply(Cancelled(), Reported(ProviderNotification.Declined), false, null, Now)
            .ShouldBe(NotificationOutcomes.Repeat);
    }

    [Theory]
    [InlineData(ProviderNotification.Authorised)]
    [InlineData(ProviderNotification.Captured)]
    public void Money_reported_for_a_cancelled_payment_is_late(string kind)
    {
        PaymentIntent intent = Cancelled();

        ProviderVerdict.Apply(intent, Reported(kind), true, null, Now).ShouldBe(NotificationOutcomes.Late);

        intent.DomainEvents.ShouldHaveSingleItem();
    }

    private static PaymentIntent Undone(UndoneStart? how)
    {
        PaymentIntent intent =
            PaymentIntent.Open(PaymentIntentId.First(OrderId.New()), 42.10m, "EUR", "default", Now);
        intent.Cancel(Now).ShouldBeTrue();
        intent.RecordSettledReference("psp_1", Now, how).ShouldBeTrue();
        intent.ClearDomainEvents();
        return intent;
    }

    [Theory]
    [InlineData(UndoneStart.Voided, ProviderNotification.Authorised)]
    [InlineData(UndoneStart.Refunded, ProviderNotification.Authorised)]
    [InlineData(UndoneStart.Refunded, ProviderNotification.Captured)]
    public void A_delayed_report_of_what_was_already_given_back_is_a_repeat(UndoneStart how, string kind)
    {
        PaymentIntent intent = Undone(how);

        ProviderVerdict.Apply(intent, Reported(kind), true, null, Now).ShouldBe(NotificationOutcomes.Repeat);

        intent.DomainEvents.ShouldBeEmpty("nobody is told of money that is already back");
        intent.NextCheckAt.ShouldBeNull();
    }

    [Theory]
    [InlineData(UndoneStart.Voided, ProviderNotification.Captured, 42.10)]
    [InlineData(UndoneStart.Refunded, ProviderNotification.Captured, 50.00)]
    [InlineData(null, ProviderNotification.Authorised, 42.10)]
    [InlineData(null, ProviderNotification.Captured, 42.10)]
    public void Money_the_undoing_did_not_give_back_is_still_late(UndoneStart? how, string kind, decimal amount)
    {
        PaymentIntent intent = Undone(how);

        ProviderVerdict.Apply(intent, Reported(kind, amount), true, null, Now).ShouldBe(NotificationOutcomes.Late);

        intent.DomainEvents.ShouldHaveSingleItem();
        intent.NextCheckAt.ShouldBe(Now, "the reconciliation loop returns it");
    }

    [Fact]
    public void A_capture_of_an_authorisation_its_cancelled_order_voided_is_late()
    {
        ProviderVerdict.Apply(Authorised(), Reported(ProviderNotification.Captured), true, null, Now)
            .ShouldBe(NotificationOutcomes.Late);
    }

    [Theory]
    [InlineData(42.10)]
    [InlineData(40.00)]
    [InlineData(0)]
    public void A_capture_of_an_authorised_payment_is_applied_for_what_was_taken(decimal taken)
    {
        PaymentIntent intent = Authorised();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured, taken), false, null, Now)
            .ShouldBe(NotificationOutcomes.Applied);

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.CapturedAmount.ShouldBe(taken);
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentCapturedDomainEvent(intent.Order, "default", "psp_1", taken, "EUR", Now));
    }

    [Fact]
    public void A_capture_of_nothing_is_applied_to_a_hold_of_nothing()
    {
        // A zero total is valid, and its despatch records a capture of zero the provider then reports.
        PaymentIntent intent = PaymentIntent.Open(PaymentIntentId.First(OrderId.New()), 0m, "EUR", "default", Now);
        intent.Authorise("psp_1", Now).ShouldBeTrue();
        intent.ClearDomainEvents();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured, 0m), false, null, Now)
            .ShouldBe(NotificationOutcomes.Applied);

        intent.CapturedAmount.ShouldBe(0m);
    }

    [Theory]
    [InlineData(42.11, "EUR")]
    [InlineData(42.10, "USD")]
    [InlineData(-1, "EUR")]
    public void A_capture_of_other_money_than_was_held_moves_nothing(decimal amount, string currency)
    {
        PaymentIntent intent = Authorised();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured, amount, currency), false, null, Now)
            .ShouldBe(NotificationOutcomes.Mismatch);

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(ProviderNotification.Captured)]
    [InlineData(ProviderNotification.Authorised)]
    public void What_a_captured_payment_already_records_is_a_repeat(string kind)
    {
        PaymentIntent intent = Captured();

        ProviderVerdict.Apply(intent, Reported(kind), false, null, Now).ShouldBe(NotificationOutcomes.Repeat);
        ProviderVerdict.Apply(intent, Reported(kind), true, null, Now)
            .ShouldBe(NotificationOutcomes.Repeat, "a cancellation after the capture refunds it; the report is old");

        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_decline_of_a_captured_payment_is_a_conflict()
    {
        ProviderVerdict.Apply(Captured(), Reported(ProviderNotification.Declined), false, null, Now)
            .ShouldBe(NotificationOutcomes.Conflict);
    }

    [Fact]
    public void A_capture_reported_for_money_taken_in_one_step_and_not_returned_is_unapplied()
    {
        PaymentIntent intent = PaymentIntent.Open(PaymentIntentId.First(OrderId.New()), 42.10m, "EUR", "default", Now);
        intent.MarkUnreturned("psp_1");

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured), false, null, Now)
            .ShouldBe(NotificationOutcomes.Unapplied, "ADR-246 stands");
    }

    private static PaymentIntent Captured()
    {
        PaymentIntent intent = Authorised();
        intent.Capture(42.10m, Now).ShouldBeTrue();
        intent.ClearDomainEvents();
        return intent;
    }

    [Theory]
    [InlineData(ProviderNotification.RefundSucceeded)]
    [InlineData(ProviderNotification.RefundFailed)]
    public void A_refunds_outcome_is_not_the_intents(string kind)
    {
        PaymentIntent intent = Pending();

        ProviderVerdict.Apply(intent, Reported(kind), false, null, Now).ShouldBe(NotificationOutcomes.Unapplied);

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
    }

    [Fact]
    public void A_capture_of_a_pending_payment_is_its_verdict_and_its_capture()
    {
        // ADR-387: a channel that charges in one step reports nothing before the capture.
        PaymentIntent intent = Pending();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured), false, null, Now)
            .ShouldBe(NotificationOutcomes.Applied);

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.DomainEvents.ShouldBe(
        [
            new PaymentAuthorisedDomainEvent(intent.Order, "psp_1", 42.10m, "EUR", Now),
            new PaymentCapturedDomainEvent(intent.Order, "default", "psp_1", 42.10m, "EUR", Now)
        ]);

        intent.ClearDomainEvents();
        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured), false, null, Now)
            .ShouldBe(NotificationOutcomes.Repeat);
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(42.11, "EUR")]
    [InlineData(42.09, "EUR")]
    [InlineData(42.10, "USD")]
    public void A_capture_of_other_money_than_was_started_moves_nothing(decimal amount, string currency)
    {
        PaymentIntent intent = Pending();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured, amount, currency), false, null, Now)
            .ShouldBe(NotificationOutcomes.Mismatch);

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Money_taken_for_a_declined_payment_is_a_conflict()
    {
        PaymentIntent intent = Pending();
        intent.Decline("card_declined", Now).ShouldBeTrue();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured), false, null, Now)
            .ShouldBe(NotificationOutcomes.Conflict);

        intent.Status.ShouldBe(PaymentIntentStatus.Declined);
    }

    [Fact]
    public void A_verdict_that_contradicts_the_recorded_one_is_a_conflict()
    {
        ProviderVerdict.Apply(Authorised(), Reported(ProviderNotification.Declined), false, null, Now)
            .ShouldBe(NotificationOutcomes.Conflict);
    }

    private static PaymentIntent DueOnDelivery()
    {
        PaymentIntent intent = PaymentIntent.Open(PaymentIntentId.First(OrderId.New()), 42.10m, "EUR", "cash", Now);
        intent.ConfirmOnDelivery("ord_1", Now).ShouldBeTrue();
        intent.ClearDomainEvents();
        return intent;
    }

    [Theory]
    [InlineData(42.10, 1)]
    [InlineData(30.00, 2)]
    public void A_collection_on_delivery_is_applied_and_a_short_one_reports_its_shortfall(decimal amount, int raised)
    {
        PaymentIntent intent = DueOnDelivery();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured, amount), false, null, Now)
            .ShouldBe(NotificationOutcomes.Applied);

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.CapturedAmount.ShouldBe(amount);
        intent.DomainEvents.Count.ShouldBe(raised);

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured, 12.10m), false, null, Now)
            .ShouldBe(NotificationOutcomes.Repeat, "an order is collected once, whatever a second report says");
        intent.CapturedAmount.ShouldBe(amount);
    }

    [Theory]
    [InlineData(30.00, 30.00, 1)]
    [InlineData(29.99, 30.00, 2)]
    [InlineData(42.10, 50.00, 1)]
    [InlineData(0.00, 0.00, 1)]
    public void A_collection_on_delivery_is_short_only_of_the_orders_amended_total(
        decimal amount,
        decimal total,
        int raised)
    {
        PaymentIntent intent = DueOnDelivery();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured, amount), false, total, Now)
            .ShouldBe(NotificationOutcomes.Applied);

        intent.CapturedAmount.ShouldBe(amount);
        intent.DomainEvents.Count.ShouldBe(raised);
        intent.CaptureFailureReason.ShouldBe(raised == 1 ? null : DeclineReasons.CollectedShort);
    }

    [Theory]
    [InlineData(42.11, "EUR")]
    [InlineData(42.10, "USD")]
    [InlineData(0.00, "EUR")]
    [InlineData(0.004, "EUR")]
    public void A_collection_that_is_not_of_this_payments_money_moves_nothing(decimal amount, string currency)
    {
        PaymentIntent intent = DueOnDelivery();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured, amount, currency), false, null, Now)
            .ShouldBe(NotificationOutcomes.Mismatch);

        intent.Status.ShouldBe(PaymentIntentStatus.OnDelivery);
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null, DeclineReasons.RefusedOnDelivery)]
    [InlineData("goods_damaged", "goods_damaged")]
    public void A_refusal_on_delivery_fails_the_capture_once_and_a_later_collection_still_applies(
        string? reason,
        string kept)
    {
        PaymentIntent intent = DueOnDelivery();
        ReportedPayment refused = new(ProviderNotification.Declined, 0m, "EUR", reason);

        ProviderVerdict.Apply(intent, refused, false, null, Now).ShouldBe(NotificationOutcomes.Applied);
        ProviderVerdict.Apply(intent, refused, false, null, Now).ShouldBe(NotificationOutcomes.Repeat);

        intent.Status.ShouldBe(PaymentIntentStatus.OnDelivery);
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentCaptureFailedDomainEvent(intent.Order, kept, Now));

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured), false, null, Now)
            .ShouldBe(NotificationOutcomes.Applied);
    }

    [Fact]
    public void A_collection_for_a_cancelled_order_is_late_and_keeps_the_money_on_record()
    {
        PaymentIntent intent = DueOnDelivery();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Captured), true, null, Now)
            .ShouldBe(NotificationOutcomes.Late);

        intent.Status.ShouldBe(PaymentIntentStatus.Captured, "a refund returns what is recorded as taken");
        intent.DomainEvents.OfType<PaymentReportedAfterCancellationDomainEvent>().ShouldHaveSingleItem();
    }

    [Fact]
    public void A_refusal_for_a_cancelled_order_says_nothing_new()
    {
        PaymentIntent intent = DueOnDelivery();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Declined), true, null, Now)
            .ShouldBe(NotificationOutcomes.Repeat);

        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_hold_reported_for_a_payment_due_on_delivery_is_a_conflict()
    {
        PaymentIntent intent = DueOnDelivery();

        ProviderVerdict.Apply(intent, Reported(ProviderNotification.Authorised), false, null, Now)
            .ShouldBe(NotificationOutcomes.Conflict);

        intent.Status.ShouldBe(PaymentIntentStatus.OnDelivery);
    }
}
