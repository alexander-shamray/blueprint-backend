using Common.Domain;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Domain.Tests;

/// <summary>ADR-257: an authorised intent is captured once, and a capture its provider declined is kept once.</summary>
public class PaymentIntentCaptureTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddMinutes(1);

    private static PaymentIntent Authorised(OrderId? order = null)
    {
        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(order ?? OrderId.New()),
            42.10m,
            "EUR",
            "wallet",
            "psp_1",
            Now);
        intent.ClearDomainEvents();
        return intent;
    }

    [Fact]
    public void A_capture_moves_an_authorised_intent_and_raises_what_was_taken()
    {
        OrderId order = OrderId.New();
        PaymentIntent intent = Authorised(order);

        intent.Capture(42.10m, Later).ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.CapturedAmount.ShouldBe(42.10m);
        intent.CapturedAt.ShouldBe(Later);
        intent.NextCheckAt.ShouldBeNull();
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentCapturedDomainEvent(order, "wallet", "psp_1", 42.10m, "EUR", Later));
    }

    [Fact]
    public void A_lower_amount_is_what_the_intent_records_as_taken()
    {
        PaymentIntent intent = Authorised();

        intent.Capture(40m, Later).ShouldBeTrue();

        intent.CapturedAmount.ShouldBe(40m);
        intent.Amount.ShouldBe(42.10m, "the authorised amount is the record of what was held");
    }

    [Fact]
    public void A_capture_raises_what_goes_back_at_once_beside_what_was_taken()
    {
        OrderId order = OrderId.New();
        PaymentIntent intent = Authorised(order);

        intent.Capture(42.10m, Later, returning: 2.50m).ShouldBeTrue();

        intent.CapturedAmount.ShouldBe(42.10m);
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(
                new PaymentCapturedDomainEvent(order, "wallet", "psp_1", 42.10m, "EUR", Later, Returning: 2.50m));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(41)]
    public void A_capture_gives_back_nothing_below_zero_or_above_what_it_takes(int returning)
    {
        PaymentIntent intent = Authorised();

        Should.Throw<DomainException>(() => intent.Capture(40m, Later, returning));

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
    }

    [Fact]
    public void A_second_capture_changes_nothing_and_raises_nothing()
    {
        PaymentIntent intent = Authorised();
        intent.Capture(40m, Later).ShouldBeTrue();
        intent.ClearDomainEvents();

        intent.Capture(42.10m, Later.AddMinutes(1)).ShouldBeFalse();

        intent.CapturedAmount.ShouldBe(40m);
        intent.CapturedAt.ShouldBe(Later);
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Money_taken_in_one_step_is_the_whole_amount_and_raises_the_verdict_before_the_capture()
    {
        PaymentIntent intent = PaymentIntent.Open(PaymentIntentId.First(OrderId.New()), 42.10m, "EUR", "default", Now);

        intent.TakeInOneStep("psp_1", Later).ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.Reference.ShouldBe("psp_1");
        intent.CapturedAmount.ShouldBe(42.10m);
        intent.CapturedAt.ShouldBe(Later);
        intent.DomainEvents.ShouldBe(
        [
            new PaymentAuthorisedDomainEvent(intent.Order, "psp_1", 42.10m, "EUR", Later),
            new PaymentCapturedDomainEvent(intent.Order, "default", "psp_1", 42.10m, "EUR", Later)
        ]);
    }

    [Fact]
    public void Only_an_authorised_intent_is_captured()
    {
        PaymentIntent pending = PaymentIntent.Open(PaymentIntentId.First(OrderId.New()), 42.10m, "EUR", "default", Now);
        PaymentIntent declined = PaymentIntent.Declined(
            PaymentIntentId.First(OrderId.New()),
            42.10m,
            "EUR",
            "default",
            "card_declined",
            Now);
        PaymentIntent cancelled = PaymentIntent.Open(
            PaymentIntentId.First(OrderId.New()),
            42.10m,
            "EUR",
            "default",
            Now);
        cancelled.Cancel(Now).ShouldBeTrue();
        PaymentIntent unreturned = PaymentIntent.Open(
            PaymentIntentId.First(OrderId.New()),
            42.10m,
            "EUR",
            "default",
            Now);
        unreturned.MarkUnreturned("psp_1");

        foreach (PaymentIntent intent in new[] { pending, declined, cancelled, unreturned })
        {
            PaymentIntentStatus before = intent.Status;
            intent.ClearDomainEvents();

            intent.Capture(42.10m, Later).ShouldBeFalse(before.ToString());

            intent.Status.ShouldBe(before);
            intent.CapturedAmount.ShouldBeNull();
            intent.DomainEvents.ShouldBeEmpty();
        }
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(42.11)]
    public void An_amount_below_nothing_or_above_what_is_held_is_a_callers_defect(double amount)
    {
        PaymentIntent intent = Authorised();

        Should.Throw<DomainException>(() => intent.Capture((decimal)amount, Later));

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
    }

    [Fact]
    public void A_declined_capture_is_kept_once_and_leaves_the_intent_authorised()
    {
        OrderId order = OrderId.New();
        PaymentIntent intent = Authorised(order);

        intent.RecordCaptureFailure("capture_expired", Later).ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
        intent.CaptureFailedAt.ShouldBe(Later);
        intent.CaptureFailureReason.ShouldBe("capture_expired");
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentCaptureFailedDomainEvent(order, "capture_expired", Later));

        intent.ClearDomainEvents();
        intent.RecordCaptureFailure("another", Later.AddMinutes(1)).ShouldBeFalse();
        intent.CaptureFailureReason.ShouldBe("capture_expired");
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_capture_failure_is_recorded_for_no_other_status()
    {
        PaymentIntent pending = PaymentIntent.Open(PaymentIntentId.First(OrderId.New()), 42.10m, "EUR", "default", Now);
        pending.RecordCaptureFailure("capture_expired", Later).ShouldBeFalse();
        pending.CaptureFailedAt.ShouldBeNull();

        PaymentIntent captured = Authorised();
        captured.Capture(42.10m, Later).ShouldBeTrue();
        captured.ClearDomainEvents();
        captured.RecordCaptureFailure("capture_expired", Later).ShouldBeFalse();
        captured.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_capture_failure_needs_its_reason()
    {
        Should.Throw<DomainException>(() => Authorised().RecordCaptureFailure(" ", Later));
    }

    [Fact]
    public void A_capture_its_provider_reports_after_a_declined_one_still_moves_the_intent()
    {
        PaymentIntent intent = Authorised();
        intent.RecordCaptureFailure("capture_expired", Later).ShouldBeTrue();

        intent.Capture(42.10m, Later.AddMinutes(5)).ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.CaptureFailedAt.ShouldBe(Later, "the declined attempt stays on the record");
    }
}
