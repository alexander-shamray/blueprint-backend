using Common.Domain;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Payments.Domain.Refunds.Events;
using Shouldly;
using Xunit;

namespace Payments.Domain.Tests;

/// <summary>ADR-372: an order's payments are apart by their sequence, and each says which it is.</summary>
public class SupplementTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private readonly OrderId _order = OrderId.New();

    private PaymentIntentId Second => new(_order, 2);

    private PaymentIntent Open(PaymentIntentId? id = null) =>
        PaymentIntent.Open(id ?? Second, 5m, "EUR", "default", Now);

    [Fact]
    public void The_first_payment_keeps_the_key_the_order_alone_gave_it()
    {
        PaymentIntentId.First(_order).Key.ShouldBe(_order.Value.ToString());
        PaymentIntentId.First(_order).IsSupplement.ShouldBeFalse();
        Second.Key.ShouldBe($"{_order.Value}-2");
        Second.IsSupplement.ShouldBeTrue();
    }

    [Fact]
    public void A_sequence_below_zero_is_a_callers_defect() =>
        Should.Throw<DomainException>(() => new PaymentIntentId(_order, -1));

    [Fact]
    public void Two_payments_of_one_order_are_not_one_entity()
    {
        PaymentIntent first = Open(PaymentIntentId.First(_order));
        PaymentIntent second = Open();

        second.ShouldNotBe(first);
        second.Order.ShouldBe(first.Order);
    }

    [Fact]
    public void Every_fact_a_supplement_raises_carries_its_sequence()
    {
        PaymentIntent taken = Open();
        taken.RequireAction("psp_2", new PaymentAction(PaymentAction.Redirect, "https://pay", Now), Now).ShouldBeTrue();
        taken.Authorise("psp_2", Now).ShouldBeTrue();
        taken.RecordCaptureFailure("expired", Now).ShouldBeTrue();
        taken.Capture(5m, Now).ShouldBeTrue();

        taken.DomainEvents.ShouldBe(
        [
            new PaymentActionRequiredDomainEvent(_order, PaymentAction.Redirect, Now, Now, 2),
            new PaymentAuthorisedDomainEvent(_order, "psp_2", 5m, "EUR", Now, Sequence: 2),
            new PaymentCaptureFailedDomainEvent(_order, "expired", Now, 2),
            new PaymentCapturedDomainEvent(_order, "default", "psp_2", 5m, "EUR", Now, 2)
        ]);
    }

    [Fact]
    public void A_supplement_ended_with_its_proposal_says_so()
    {
        PaymentIntent waiting = Open();

        waiting.Cancel(Now, DeclineReasons.ProposalClosed).ShouldBeTrue();

        waiting.Status.ShouldBe(PaymentIntentStatus.Cancelled);
        waiting.DeclineReason.ShouldBe(DeclineReasons.ProposalClosed);
        waiting.DomainEvents.ShouldHaveSingleItem()
            .ShouldBe(new PaymentDeclinedDomainEvent(_order, DeclineReasons.ProposalClosed, Now, 2));
    }

    [Fact]
    public void A_supplements_void_is_not_keyed_by_the_order_whose_first_void_is()
    {
        PaymentIntent held = Open();
        held.Authorise("psp_2", Now).ShouldBeTrue();

        Refund released = Refund.Voided(held, Now, DeclineReasons.ProposalClosed);

        released.Id.Value.ShouldNotBe(_order.Value);
        released.Payment.ShouldBe(Second);
        released.Reason.ShouldBe(DeclineReasons.ProposalClosed);
        released.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentRefundedDomainEvent>().Sequence.ShouldBe(2);
    }

    [Fact]
    public void What_one_payment_returned_is_not_taken_off_another()
    {
        PaymentIntent held = Open();
        held.Authorise("psp_2", Now).ShouldBeTrue();
        held.Capture(5m, Now).ShouldBeTrue();
        Refund others = Refund.Requested(
            RefundId.New(),
            PaymentIntentId.First(_order),
            "psp_1",
            3m,
            "EUR",
            "goodwill",
            Now);
        Refund own = Refund.Requested(RefundId.New(), Second, "psp_2", 1m, "EUR", "goodwill", Now);

        Refund.Refundable(held, [others, own]).ShouldBe(4m);
    }
}
