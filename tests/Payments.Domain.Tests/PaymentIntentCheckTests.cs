using Common.Domain;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Domain.Tests;

/// <summary>An intent says when its provider is next asked about it, and stops owing a check once settled.</summary>
public class PaymentIntentCheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddMinutes(1);

    private static readonly PaymentAction Redirect =
        new(PaymentAction.Redirect, "https://pay.invalid/one", Now.AddMinutes(15));

    private static PaymentIntent Opened() => PaymentIntent.Open(
        PaymentIntentId.First(OrderId.New()),
        42.10m,
        "EUR",
        "default",
        Now);

    private static PaymentIntent AwaitingCustomer()
    {
        PaymentIntent intent = Opened();
        intent.RequireAction("psp_1", Redirect, Now).ShouldBeTrue();
        return intent;
    }

    [Fact]
    public void An_opened_intent_owes_a_check_from_the_moment_it_was_opened()
    {
        Opened().NextCheckAt.ShouldBe(Now);
    }

    [Fact]
    public void Money_found_taken_with_no_reference_recorded_is_reported_and_owed_back_once()
    {
        PaymentIntent intent = Opened();
        intent.FindTakenAfterCancellation("psp_1", Now).ShouldBeFalse("a pending payment's capture is its verdict");
        intent.Cancel(Now).ShouldBeTrue();
        intent.ClearDomainEvents();

        intent.FindTakenAfterCancellation("psp_1", Later).ShouldBeTrue();
        intent.FindTakenAfterCancellation("psp_2", Later).ShouldBeFalse();

        intent.Reference.ShouldBe("psp_1");
        intent.OwesReturn.ShouldBeTrue();
        intent.NextCheckAt.ShouldBe(Later);
        intent.DomainEvents.ShouldHaveSingleItem()
            .ShouldBe(new PaymentReportedAfterCancellationDomainEvent(intent.Order, "psp_1", Later));
    }

    [Fact]
    public void Money_found_taken_needs_the_providers_reference()
    {
        Should.Throw<DomainException>(() => Opened().FindTakenAfterCancellation(" ", Now));
    }

    [Fact]
    public void An_intent_settled_as_it_was_opened_owes_none()
    {
        PaymentIntent.Authorised(
            PaymentIntentId.First(OrderId.New()),
            1m,
            "EUR",
            "default",
            "psp_1",
            Now).NextCheckAt.ShouldBeNull();
        PaymentIntent.Declined(PaymentIntentId.First(OrderId.New()), 1m, "EUR", "default", "card_declined", Now)
            .NextCheckAt.ShouldBeNull();
    }

    [Fact]
    public void Waiting_on_the_customer_leaves_the_check_owed()
    {
        AwaitingCustomer().NextCheckAt.ShouldBe(Now);
    }

    [Fact]
    public void A_verdict_ends_the_checks()
    {
        PaymentIntent authorised = AwaitingCustomer();
        authorised.Authorise("psp_1", Later).ShouldBeTrue();
        authorised.NextCheckAt.ShouldBeNull();

        PaymentIntent declined = AwaitingCustomer();
        declined.Decline("card_declined", Later).ShouldBeTrue();
        declined.NextCheckAt.ShouldBeNull();
    }

    [Fact]
    public void Money_taken_in_one_step_ends_the_checks()
    {
        PaymentIntent intent = AwaitingCustomer();

        intent.TakeInOneStep("psp_1", Later).ShouldBeTrue();

        intent.NextCheckAt.ShouldBeNull();
    }

    [Fact]
    public void A_cancellation_keeps_the_check_owed_for_a_payment_its_provider_holds()
    {
        PaymentIntent intent = AwaitingCustomer();

        intent.Cancel(Later).ShouldBeTrue();

        // The customer may still pay at the provider, and nothing else would find that money (ADR-235).
        intent.NextCheckAt.ShouldBe(Now);
    }

    [Fact]
    public void A_cancellation_keeps_the_check_owed_for_a_payment_no_answer_was_recorded_for()
    {
        PaymentIntent intent = Opened();

        intent.Cancel(Later).ShouldBeTrue();

        // Start may have reached the provider all the same, and a check by its key is what finds out (ADR-253).
        intent.NextCheckAt.ShouldBe(Now);
    }

    [Fact]
    public void A_payment_reported_after_its_cancellation_owes_a_check_at_once()
    {
        PaymentIntent intent = AwaitingCustomer();
        intent.Cancel(Now).ShouldBeTrue();

        intent.ReportPaidAfterCancellation(Later).ShouldBeTrue();

        // ADR-255: the loop that finds the check due is what returns the money.
        intent.NextCheckAt.ShouldBe(Later);
        intent.OwesReturn.ShouldBeTrue();
    }

    [Fact]
    public void A_late_payments_return_is_recorded_once_and_ends_the_checks()
    {
        PaymentIntent intent = AwaitingCustomer();
        intent.Cancel(Now);
        intent.ReportPaidAfterCancellation(Later);

        intent.RecordReturnAfterCancellation(Later.AddMinutes(1)).ShouldBeTrue();
        intent.RecordReturnAfterCancellation(Later.AddMinutes(2)).ShouldBeFalse();

        intent.PaidAfterCancellationReturnedAt.ShouldBe(Later.AddMinutes(1));
        intent.NextCheckAt.ShouldBeNull();
        intent.OwesReturn.ShouldBeFalse();
    }

    [Fact]
    public void A_cancelled_payment_nothing_was_reported_for_has_no_return_to_record()
    {
        PaymentIntent intent = AwaitingCustomer();
        intent.Cancel(Now);

        intent.RecordReturnAfterCancellation(Later).ShouldBeFalse();

        intent.PaidAfterCancellationReturnedAt.ShouldBeNull();
        intent.NextCheckAt.ShouldNotBeNull();
    }

    [Fact]
    public void A_payment_is_reported_paid_after_its_cancellation_once()
    {
        PaymentIntent intent = AwaitingCustomer();
        intent.Cancel(Now);
        intent.ClearDomainEvents();

        intent.ReportPaidAfterCancellation(Later).ShouldBeTrue();
        intent.ReportPaidAfterCancellation(Later.AddMinutes(1)).ShouldBeFalse();

        // Whichever of a notification and a reconciliation comes second finds the report made (ADR-252).
        intent.DomainEvents.Count.ShouldBe(1);
        intent.PaidAfterCancellationReportedAt.ShouldBe(Later);
    }

    [Fact]
    public void Checks_are_stopped_once()
    {
        PaymentIntent intent = AwaitingCustomer();

        intent.StopChecking().ShouldBeTrue();
        intent.StopChecking().ShouldBeFalse();

        intent.NextCheckAt.ShouldBeNull();
    }
}
