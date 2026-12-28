using Common.Domain;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Shouldly;
using Xunit;

namespace Payments.Domain.Tests;

/// <summary>An order's first payment may be attempted again, at a new amount, once the one before has ended.
/// </summary>
public class PaymentAttemptTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly OrderId _order = OrderId.New();

    private PaymentIntent Open(PaymentIntentId? id = null) =>
        PaymentIntent.Open(id ?? PaymentIntentId.First(_order), 5m, "EUR", "default", Now);

    private PaymentIntent Waiting()
    {
        PaymentIntent intent = Open();
        intent.RequireAction("psp_1", new PaymentAction(PaymentAction.Redirect, "https://pay", Now), Now);
        intent.ClearDomainEvents();
        return intent;
    }

    [Fact]
    public void The_first_attempt_keeps_the_orders_key_and_a_later_one_has_its_own()
    {
        PaymentIntentId.First(_order).ShouldBe(new PaymentIntentId(_order, 0));
        PaymentIntentId.First(_order).Key.ShouldBe(_order.Value.ToString());

        PaymentIntentId second = PaymentIntentId.First(_order, 2);
        second.Sequence.ShouldBe(-1);
        second.Attempt.ShouldBe(2);
        second.IsSupplement.ShouldBeFalse();
        second.Key.ShouldBe($"{_order.Value}-a2");

        Should.Throw<DomainException>(() => PaymentIntentId.First(_order, 0));
    }

    [Fact]
    public void A_supplement_is_of_the_first_attempt() => new PaymentIntentId(_order, 2).Attempt.ShouldBe(1);

    [Fact]
    public void An_attempt_ended_with_its_payment_voided_says_so_at_once_and_declines_nothing()
    {
        PaymentIntent intent = Waiting();

        intent.EndAttempt(Now, settled: true).ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Cancelled);
        intent.IsEndedAttempt.ShouldBeTrue();
        intent.Action.ShouldBeNull();
        intent.NextCheckAt.ShouldNotBeNull("the customer may still pay what the provider holds");
        intent.EndSaidAt.ShouldBe(Now);
        intent.StopChecking().ShouldBeTrue();
        intent.DomainEvents.ShouldHaveSingleItem().ShouldBe(new PaymentAttemptEndedDomainEvent(_order, 1, Now));
    }

    [Fact]
    public void Only_an_attempt_that_ended_for_a_new_price_is_named_as_ended()
    {
        PaymentIntent live = Open(PaymentIntentId.First(_order, 2));
        live.EndedAttempt.ShouldBeNull();

        PaymentIntent cancelled = Waiting();
        cancelled.Cancel(Now);
        cancelled.EndedAttempt.ShouldBeNull("the order was cancelled, so no attempt follows");

        live.EndAttempt(Now, settled: false).ShouldBeTrue();
        live.EndedAttempt.ShouldBe(2);
    }

    [Fact]
    public void An_attempt_ended_while_its_provider_is_asked_says_nothing_until_that_is_settled()
    {
        PaymentIntent intent = Open();
        intent.EndAttempt(Now, settled: false).ShouldBeTrue();
        intent.DomainEvents.ShouldBeEmpty();

        intent.RecordSettledReference("psp_1", Now).ShouldBeTrue();

        intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentAttemptEndedDomainEvent>();
        intent.SettleEndedAttempt(Now).ShouldBeFalse("it is answered once");
    }

    [Fact]
    public void An_ended_attempt_whose_provider_holds_nothing_is_settled_once()
    {
        PaymentIntent intent = Open(PaymentIntentId.First(_order, 2));
        intent.EndAttempt(Now, settled: false);

        DateTimeOffset said = Now.AddMinutes(1);
        intent.IsSettledAttempt.ShouldBeFalse();
        intent.SettleEndedAttempt(said).ShouldBeTrue();

        intent.IsSettledAttempt.ShouldBeTrue();
        intent.EndSaidAt.ShouldBe(said);
        intent.NextCheckAt.ShouldNotBeNull("a payment may still turn up under its key (ADR-253)");
        intent.DomainEvents.ShouldHaveSingleItem().ShouldBe(new PaymentAttemptEndedDomainEvent(_order, 2, said));
        intent.SettleEndedAttempt(said.AddHours(1)).ShouldBeFalse();
        intent.EndSaidAt.ShouldBe(said);

        intent.StopChecking().ShouldBeTrue();
        intent.IsSettledAttempt.ShouldBeTrue("its checks ended, and its end was said");
    }

    [Fact]
    public void An_unsettled_end_is_next_checked_when_it_can_be_said_however_far_its_checks_had_backed_off()
    {
        PaymentIntent intent = Open();
        DateTimeOffset ended = Now.AddHours(1);

        intent.EndAttempt(ended, settled: false).ShouldBeTrue();

        intent.NextCheckAt.ShouldBe(ended + PaymentIntent.StartInFlight);
    }

    [Fact]
    public void An_end_said_on_settling_is_not_said_again_by_a_late_reference()
    {
        PaymentIntent intent = Open();
        intent.EndAttempt(Now, settled: false);
        intent.SettleEndedAttempt(Now);

        intent.RecordSettledReference("psp_1", Now).ShouldBeTrue();

        intent.Reference.ShouldBe("psp_1");
        intent.NextCheckAt.ShouldBeNull("the payment was undone, so nothing is left to find");
        intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentAttemptEndedDomainEvent>();
    }

    [Fact]
    public void A_late_reference_for_an_attempt_that_never_opened_says_nothing_again()
    {
        PaymentIntent intent =
            PaymentIntent.NeverOpened(PaymentIntentId.First(_order), 5m, "EUR", "default", Now);

        intent.RecordSettledReference("psp_1", Now).ShouldBeTrue();

        intent.Reference.ShouldBe("psp_1");
        intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentAttemptEndedDomainEvent>();
    }

    [Fact]
    public void Checks_do_not_stop_while_an_ended_attempts_end_is_unsaid()
    {
        PaymentIntent intent = Open();
        intent.EndAttempt(Now, settled: false);

        intent.StopChecking().ShouldBeFalse();

        intent.NextCheckAt.ShouldNotBeNull();
        intent.SettleEndedAttempt(Now).ShouldBeTrue();
    }

    [Fact]
    public void An_attempt_ended_after_its_checks_stopped_is_still_owed_its_end()
    {
        PaymentIntent intent = Open();
        intent.StopChecking();

        intent.EndAttempt(Now, settled: false);

        intent.NextCheckAt.ShouldBe(Now + PaymentIntent.StartInFlight);
        intent.SettleEndedAttempt(Now).ShouldBeTrue();
    }

    [Fact]
    public void An_attempt_with_no_reference_is_not_ended_as_settled()
    {
        PaymentIntent intent = Open();

        Should.Throw<DomainException>(() => intent.EndAttempt(Now, settled: true));

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
    }

    [Fact]
    public void An_attempt_its_provider_holds_is_not_ended_as_unsettled()
    {
        PaymentIntent intent = Waiting();

        Should.Throw<DomainException>(() => intent.EndAttempt(Now, settled: false));

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
    }

    [Fact]
    public void A_payment_cancelled_with_its_order_is_no_ended_attempt()
    {
        PaymentIntent intent = Open();
        intent.Cancel(Now);
        intent.ClearDomainEvents();

        intent.SettleEndedAttempt(Now).ShouldBeFalse();
        intent.RecordSettledReference("psp_1", Now).ShouldBeTrue();

        intent.IsEndedAttempt.ShouldBeFalse();
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Money_reported_for_an_ended_attempt_is_owed_back_and_raises_no_review()
    {
        PaymentIntent intent = Waiting();
        intent.EndAttempt(Now, settled: true);
        intent.ClearDomainEvents();

        intent.ReportPaidAfterCancellation(Now).ShouldBeTrue();

        intent.OwesReturn.ShouldBeTrue();
        intent.DomainEvents.ShouldBeEmpty("the order goes on, so the review's reason would be false");
    }

    [Fact]
    public void An_unsaid_end_is_said_once_its_moneys_return_was_recorded_by_hand()
    {
        PaymentIntent intent = Open();
        intent.EndAttempt(Now, settled: false);
        intent.FindTakenAfterCancellation("psp_1", Now).ShouldBeTrue();
        intent.SettleReturnedAttempt(Now).ShouldBeFalse("its money is still held");
        intent.EndSaidAt.ShouldBeNull();
        ReturnedByHand(intent);

        DateTimeOffset said = Now.AddMinutes(5);
        intent.SettleReturnedAttempt(said).ShouldBeTrue();
        intent.SettleReturnedAttempt(said.AddMinutes(1)).ShouldBeFalse();

        intent.EndSaidAt.ShouldBe(said);
        intent.NextCheckAt.ShouldBeNull();
        intent.DomainEvents.ShouldHaveSingleItem().ShouldBe(new PaymentAttemptEndedDomainEvent(_order, 1, said));
    }

    [Fact]
    public void A_cancelled_orders_payment_returned_by_hand_has_no_end_to_say()
    {
        PaymentIntent intent = Open();
        intent.Cancel(Now);
        intent.FindTakenAfterCancellation("psp_1", Now).ShouldBeTrue();
        intent.ClearDomainEvents();
        ReturnedByHand(intent);

        intent.SettleReturnedAttempt(Now).ShouldBeFalse();

        intent.DomainEvents.ShouldBeEmpty();
    }

    // As the runbook's statement leaves the row: no method records a return without saying the end.
    private static void ReturnedByHand(PaymentIntent intent) =>
        typeof(PaymentIntent)
            .GetProperty(nameof(PaymentIntent.PaidAfterCancellationReturnedAt))!
            .SetValue(intent, Now);

    [Fact]
    public void An_attempt_that_never_opened_is_ended_and_leaves_nothing_to_check()
    {
        PaymentIntent intent =
            PaymentIntent.NeverOpened(PaymentIntentId.First(_order), 5m, "EUR", "default", Now);

        intent.IsSettledAttempt.ShouldBeTrue();
        intent.EndSaidAt.ShouldBe(Now);
        intent.NextCheckAt.ShouldBeNull();
        intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentAttemptEndedDomainEvent>();
    }

    [Theory]
    [InlineData(PaymentIntentStatus.Authorised)]
    [InlineData(PaymentIntentStatus.Captured)]
    [InlineData(PaymentIntentStatus.Declined)]
    [InlineData(PaymentIntentStatus.OnDelivery)]
    public void A_payment_with_its_verdict_is_not_ended(PaymentIntentStatus status)
    {
        PaymentIntent intent = Open();
        switch (status)
        {
            case PaymentIntentStatus.Authorised:
                intent.Authorise("psp_1", Now);
                break;
            case PaymentIntentStatus.Captured:
                intent.TakeInOneStep("psp_1", Now);
                break;
            case PaymentIntentStatus.Declined:
                intent.Decline("card_declined", Now);
                break;
            default:
                intent.ConfirmOnDelivery("cod_1", Now);
                break;
        }

        intent.ClearDomainEvents();

        intent.EndAttempt(Now, settled: true).ShouldBeFalse();

        intent.Status.ShouldBe(status);
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_supplement_is_no_attempt_to_end()
    {
        PaymentIntentId supplement = new(_order, 2);

        Should.Throw<DomainException>(() => Open(supplement).EndAttempt(Now, settled: true));
        Should.Throw<DomainException>(
            () => PaymentIntent.NeverOpened(supplement, 5m, "EUR", "default", Now));
    }

    [Fact]
    public void A_later_attempt_cancelled_with_its_order_still_declines()
    {
        PaymentIntent intent = Open(PaymentIntentId.First(_order, 2));

        intent.Cancel(Now).ShouldBeTrue();

        intent.DomainEvents.ShouldHaveSingleItem()
            .ShouldBe(new PaymentDeclinedDomainEvent(_order, DeclineReasons.OrderCancelled, Now, -1));
    }

    [Fact]
    public void A_later_attempts_void_is_not_keyed_by_the_order_which_the_first_may_have_taken()
    {
        PaymentIntent held = Open(PaymentIntentId.First(_order, 2));
        held.Authorise("psp_2", Now);

        Refund released = Refund.Voided(held, Now);

        released.Id.Value.ShouldNotBe(_order.Value);
        released.Payment.ShouldBe(held.Id);
    }
}
