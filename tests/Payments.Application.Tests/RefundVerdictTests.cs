using Payments.Application.Provider;
using Payments.Application.Refunds;
using Payments.Domain.Intents;
using Payments.Domain.Notifications;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Payments.Domain.Refunds.Events;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-258: what a provider's word on one refund does to its row, by the status it finds.</summary>
public class RefundVerdictTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private readonly OrderId _order = OrderId.New();

    private PaymentIntent Captured()
    {
        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(_order),
            42.10m,
            "EUR",
            "default",
            "psp_1",
            Now.AddHours(-1));
        intent.Capture(42.10m, Now.AddMinutes(-30)).ShouldBeTrue();
        intent.ClearDomainEvents();
        return intent;
    }

    private Refund Accepted(PaymentIntent intent, decimal amount = 10m, Guid? id = null)
    {
        Refund refund = Refund.Requested(
            new RefundId(id ?? Guid.CreateVersion7()),
            PaymentIntentId.First(_order),
            "psp_1",
            amount,
            "EUR",
            "goodwill",
            Now.AddMinutes(-5));
        intent.AwaitRefund(Now.AddMinutes(-5));
        return refund;
    }

    private static string Apply(
        PaymentIntent intent,
        IReadOnlyList<Refund> held,
        Guid? id,
        string kind,
        decimal amount = 10m,
        string currency = "EUR") =>
        RefundVerdict.Apply(intent, held, id, kind, amount, currency, Now);

    [Fact]
    public void A_refund_reported_succeeded_is_settled_once_and_its_check_is_no_longer_owed()
    {
        PaymentIntent intent = Captured();
        Refund refund = Accepted(intent);

        Apply(intent, [refund], refund.Id.Value, ProviderNotification.RefundSucceeded)
            .ShouldBe(NotificationOutcomes.Applied);
        Apply(intent, [refund], refund.Id.Value, ProviderNotification.RefundSucceeded)
            .ShouldBe(NotificationOutcomes.Repeat);

        refund.Status.ShouldBe(RefundStatus.Succeeded);
        refund.SettledAt.ShouldBe(Now);
        refund.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundedDomainEvent(_order, refund.Id, "default", "psp_1", 10m, "EUR", Now));
        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.NextCheckAt.ShouldBeNull();
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(ProviderNotification.RefundSucceeded)]
    [InlineData(ProviderNotification.RefundFailed)]
    public void A_refund_settled_later_names_the_attempt_only_where_its_payment_had_ended(string kind)
    {
        PaymentIntent ended = PaymentIntent.Open(PaymentIntentId.First(_order), 42.10m, "EUR", "default", Now);
        ended.EndAttempt(Now, settled: false).ShouldBeTrue();
        PaymentIntent live = PaymentIntent.Authorised(
            PaymentIntentId.First(_order, 2),
            42.10m,
            "EUR",
            "default",
            "psp_1",
            Now);
        live.Capture(42.10m, Now).ShouldBeTrue();

        // The sender's own reason is free text, so it proves nothing about the payment.
        Named(ended, kind).ShouldBe(1);
        Named(live, kind).ShouldBeNull();
    }

    private static int? Named(PaymentIntent intent, string kind)
    {
        Refund refund = Refund.Requested(
            RefundId.New(),
            intent.Id,
            "psp_1",
            10m,
            "EUR",
            DeclineReasons.Repriced,
            Now);
        Apply(intent, [refund], refund.Id.Value, kind).ShouldBe(NotificationOutcomes.Applied);

        object raised = refund.DomainEvents.ShouldHaveSingleItem();
        return raised is PaymentRefundedDomainEvent refunded
            ? refunded.EndedAttempt
            : raised.ShouldBeOfType<PaymentRefundFailedDomainEvent>().EndedAttempt;
    }

    [Fact]
    public void A_refund_reported_failed_is_a_report_for_a_person_under_the_one_reason_a_report_can_give()
    {
        PaymentIntent intent = Captured();
        Refund refund = Accepted(intent);

        Apply(intent, [refund], refund.Id.Value, ProviderNotification.RefundFailed)
            .ShouldBe(NotificationOutcomes.Applied);

        refund.Status.ShouldBe(RefundStatus.Failed);
        refund.FailureReason.ShouldBe(RefundVerdict.FailedLater);
        refund.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundFailedDomainEvent(_order, refund.Id, RefundVerdict.FailedLater, Now));
        Refund.Refundable(intent, [refund]).ShouldBe(42.10m, "money that did not go back is refundable again");
    }

    [Theory]
    [InlineData(ProviderNotification.RefundSucceeded, ProviderNotification.RefundFailed)]
    [InlineData(ProviderNotification.RefundFailed, ProviderNotification.RefundSucceeded)]
    public void A_settled_refund_reported_the_other_way_is_a_conflict_and_does_not_move(string first, string then)
    {
        PaymentIntent intent = Captured();
        Refund refund = Accepted(intent);
        Apply(intent, [refund], refund.Id.Value, first);
        RefundStatus settled = refund.Status;
        refund.ClearDomainEvents();

        Apply(intent, [refund], refund.Id.Value, then).ShouldBe(NotificationOutcomes.Conflict);

        refund.Status.ShouldBe(settled);
        refund.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_refund_this_service_does_not_hold_is_unapplied()
    {
        // Made at the provider's console; this service's own is a row before its lock lets a report in.
        PaymentIntent intent = Captured();
        Refund refund = Accepted(intent);

        Apply(intent, [refund], Guid.CreateVersion7(), ProviderNotification.RefundSucceeded)
            .ShouldBe(NotificationOutcomes.Unapplied);
        Apply(intent, [refund], null, ProviderNotification.RefundSucceeded)
            .ShouldBe(NotificationOutcomes.Unapplied);

        refund.Status.ShouldBe(RefundStatus.Accepted);
        intent.NextCheckAt.ShouldNotBeNull();
    }

    [Fact]
    public void A_void_is_no_refund_a_report_can_settle()
    {
        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(_order),
            42.10m,
            "EUR",
            "default",
            "psp_1",
            Now.AddHours(-1));
        Refund theVoid = Refund.Voided(intent, Now);

        Apply(intent, [theVoid], _order.Value, ProviderNotification.RefundFailed, 42.10m)
            .ShouldBe(NotificationOutcomes.Unapplied);

        theVoid.Status.ShouldBe(RefundStatus.Succeeded);
    }

    [Theory]
    [InlineData(9.99, "EUR")]
    [InlineData(10, "USD")]
    public void A_report_of_other_money_is_a_mismatch_and_settles_nothing(double amount, string currency)
    {
        PaymentIntent intent = Captured();
        Refund refund = Accepted(intent);

        Apply(intent, [refund], refund.Id.Value, ProviderNotification.RefundSucceeded, (decimal)amount, currency)
            .ShouldBe(NotificationOutcomes.Mismatch);

        refund.Status.ShouldBe(RefundStatus.Accepted);
    }

    [Fact]
    public void The_check_stays_owed_while_another_refund_waits()
    {
        PaymentIntent intent = Captured();
        Refund first = Accepted(intent);
        Refund second = Accepted(intent, 5m);

        Apply(intent, [first, second], first.Id.Value, ProviderNotification.RefundSucceeded);
        intent.NextCheckAt.ShouldNotBeNull();

        Apply(intent, [first, second], second.Id.Value, ProviderNotification.RefundFailed, 5m);
        intent.NextCheckAt.ShouldBeNull();
    }

    [Fact]
    public void A_one_step_refund_that_comes_back_later_ends_the_intents_wait_as_the_decline_it_would_have_been()
    {
        // ADR-246 kept the money for a person; ADR-258 settles it where the provider does.
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(_order),
            42.10m,
            "EUR",
            "default",
            Now.AddHours(-1));
        intent.MarkUnreturned("psp_1");
        Refund refund = Accepted(intent, 42.10m, RefundRequest.OneStepRefundId(_order.Value));

        Apply(intent, [refund], refund.Id.Value, ProviderNotification.RefundSucceeded, 42.10m)
            .ShouldBe(NotificationOutcomes.Applied);

        intent.Status.ShouldBe(PaymentIntentStatus.Declined);
        intent.DeclineReason.ShouldBe(DeclineReasons.OneStepUnsupported);
        intent.NextCheckAt.ShouldBeNull();
        intent.DomainEvents.ShouldBeEmpty("the saga heard of this order when the start faulted; a person holds it");
    }

    [Fact]
    public void A_one_step_refund_that_fails_later_leaves_the_money_unreturned_for_a_person()
    {
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(_order),
            42.10m,
            "EUR",
            "default",
            Now.AddHours(-1));
        intent.MarkUnreturned("psp_1");
        Refund refund = Accepted(intent, 42.10m, RefundRequest.OneStepRefundId(_order.Value));

        Apply(intent, [refund], refund.Id.Value, ProviderNotification.RefundFailed, 42.10m)
            .ShouldBe(NotificationOutcomes.Applied);

        intent.Status.ShouldBe(PaymentIntentStatus.Unreturned);
        intent.NextCheckAt.ShouldBeNull();
        refund.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentRefundFailedDomainEvent>();
    }

    [Fact]
    public void A_cancelled_intents_checks_are_not_this_verdicts_to_end()
    {
        // ADR-255's late return is checked until the loop records what came of it.
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(_order),
            42.10m,
            "EUR",
            "default",
            Now.AddHours(-1));
        PaymentAction action = new(PaymentAction.Redirect, "https://pay.invalid/1", Now.AddMinutes(15));
        intent.RequireAction("psp_1", action, Now.AddHours(-1));
        intent.Cancel(Now.AddMinutes(-10));
        intent.ReportPaidAfterCancellation(Now.AddMinutes(-9));
        Refund refund = Refund.Requested(
            new RefundId(RefundRequest.LateRefundId(_order.Value)),
            PaymentIntentId.First(_order),
            "psp_1",
            42.10m,
            "EUR",
            DeclineReasons.OrderCancelled,
            Now.AddMinutes(-5));

        Apply(intent, [refund], refund.Id.Value, ProviderNotification.RefundSucceeded, 42.10m)
            .ShouldBe(NotificationOutcomes.Applied);

        intent.Status.ShouldBe(PaymentIntentStatus.Cancelled);
        intent.NextCheckAt.ShouldNotBeNull();
    }
}
