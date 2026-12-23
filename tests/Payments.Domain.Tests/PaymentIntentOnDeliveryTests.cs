using Common.Domain;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Domain.Tests;

/// <summary>ADR-271: an intent whose money is collected on delivery holds nothing and is collected once.</summary>
public class PaymentIntentOnDeliveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddDays(2);

    private static PaymentIntent Pending() =>
        PaymentIntent.Open(PaymentIntentId.First(OrderId.New()), 42.10m, "EUR", "cash", Now);

    private static PaymentIntent Due()
    {
        PaymentIntent intent = Pending();
        intent.ConfirmOnDelivery("ord_1", Now).ShouldBeTrue();
        intent.ClearDomainEvents();
        return intent;
    }

    [Fact]
    public void A_pending_intent_lets_its_order_go_ahead_with_nothing_held()
    {
        PaymentIntent intent = Pending();

        intent.ConfirmOnDelivery("ord_1", Now).ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.OnDelivery);
        intent.Reference.ShouldBe("ord_1");
        intent.CapturedAmount.ShouldBeNull();
        intent.NextCheckAt.ShouldBeNull("no provider holds a payment to ask about");
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentAuthorisedDomainEvent(intent.Order, "ord_1", 42.10m, "EUR", Now, OnDelivery: true));
    }

    [Fact]
    public void A_payment_nobody_could_report_is_a_callers_defect()
    {
        Should.Throw<DomainException>(() => Pending().ConfirmOnDelivery(" ", Now));
    }

    [Fact]
    public void Only_a_pending_intent_becomes_due_on_delivery()
    {
        PaymentIntent cancelled = Pending();
        cancelled.Cancel(Now).ShouldBeTrue();
        cancelled.ClearDomainEvents();

        cancelled.ConfirmOnDelivery("ord_1", Now).ShouldBeFalse();
        cancelled.Status.ShouldBe(PaymentIntentStatus.Cancelled);
        cancelled.DomainEvents.ShouldBeEmpty();

        Due().ConfirmOnDelivery("ord_1", Now).ShouldBeFalse();
    }

    [Fact]
    public void The_whole_amount_collected_is_a_capture_and_nothing_else()
    {
        PaymentIntent intent = Due();

        intent.Collect(42.10m, due: 42.10m, orderCancelled: false, Later).ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.CapturedAmount.ShouldBe(42.10m);
        intent.CapturedAt.ShouldBe(Later);
        intent.CaptureFailedAt.ShouldBeNull();
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentCapturedDomainEvent(intent.Order, "cash", "ord_1", 42.10m, "EUR", Later));
    }

    [Fact]
    public void Less_than_was_due_is_captured_and_the_shortfall_is_for_a_person()
    {
        PaymentIntent intent = Due();

        intent.Collect(30m, due: 42.10m, orderCancelled: false, Later).ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.CapturedAmount.ShouldBe(30m);
        intent.CaptureFailureReason.ShouldBe(DeclineReasons.CollectedShort);
        intent.DomainEvents.ShouldBe(
            [
                new PaymentCapturedDomainEvent(intent.Order, "cash", "ord_1", 30m, "EUR", Later),
                new PaymentCaptureFailedDomainEvent(intent.Order, DeclineReasons.CollectedShort, Later)
            ]);
    }

    [Fact]
    public void A_refusal_is_kept_once_and_leaves_the_payment_collectable()
    {
        PaymentIntent intent = Due();

        intent.RecordCaptureFailure(DeclineReasons.RefusedOnDelivery, Now).ShouldBeTrue();
        intent.RecordCaptureFailure("not_at_home", Later).ShouldBeFalse();

        intent.Status.ShouldBe(PaymentIntentStatus.OnDelivery);
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentCaptureFailedDomainEvent(intent.Order, DeclineReasons.RefusedOnDelivery, Now));

        intent.Collect(42.10m, due: 42.10m, orderCancelled: false, Later).ShouldBeTrue();
        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
    }

    [Fact]
    public void Money_collected_for_a_cancelled_order_is_recorded_and_reported_as_that()
    {
        PaymentIntent intent = Due();

        intent.Collect(30m, due: 42.10m, orderCancelled: true, Later).ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.DomainEvents.ShouldBe(
            [
                new PaymentCapturedDomainEvent(intent.Order, "cash", "ord_1", 30m, "EUR", Later),
                new PaymentReportedAfterCancellationDomainEvent(intent.Order, "ord_1", Later)
            ],
            "a cancelled order has no shortfall");
    }

    [Fact]
    public void A_second_collection_changes_nothing_and_raises_nothing()
    {
        PaymentIntent intent = Due();
        intent.Collect(30m, due: 42.10m, orderCancelled: false, Now).ShouldBeTrue();
        intent.ClearDomainEvents();

        intent.Collect(12.10m, due: 42.10m, orderCancelled: false, Later).ShouldBeFalse();

        intent.CapturedAmount.ShouldBe(30m);
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void The_amended_total_collected_whole_is_a_capture_and_nothing_else()
    {
        PaymentIntent intent = Due();

        intent.Collect(30m, due: 30m, orderCancelled: false, Later).ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.CapturedAmount.ShouldBe(30m);
        intent.CaptureFailedAt.ShouldBeNull("ADR-323: the order came to less, and all of it was paid");
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentCapturedDomainEvent(intent.Order, "cash", "ord_1", 30m, "EUR", Later));
    }

    [Fact]
    public void Less_than_the_amended_total_is_short()
    {
        PaymentIntent intent = Due();

        intent.Collect(29.99m, due: 30m, orderCancelled: false, Later).ShouldBeTrue();

        intent.CapturedAmount.ShouldBe(29.99m);
        intent.CaptureFailureReason.ShouldBe(DeclineReasons.CollectedShort);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(42.11)]
    public void What_is_due_below_nothing_or_above_what_was_opened_is_a_callers_defect(double due)
    {
        PaymentIntent intent = Due();

        Should.Throw<DomainException>(() => intent.Collect(0m, (decimal)due, orderCancelled: false, Later));

        intent.Status.ShouldBe(PaymentIntentStatus.OnDelivery);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(42.11)]
    public void An_amount_below_nothing_or_above_what_was_due_is_a_callers_defect(double amount)
    {
        PaymentIntent intent = Due();

        Should.Throw<DomainException>(() => intent.Collect((decimal)amount, due: 42.10m, orderCancelled: false, Later));

        intent.Status.ShouldBe(PaymentIntentStatus.OnDelivery);
    }

    [Fact]
    public void A_capture_takes_nothing_from_a_payment_due_on_delivery()
    {
        PaymentIntent intent = Due();

        intent.Capture(42.10m, Later).ShouldBeFalse("nothing is held to take");

        intent.Status.ShouldBe(PaymentIntentStatus.OnDelivery);
    }
}
