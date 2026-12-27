using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Domain.Tests;

/// <summary>ADR-258: an intent whose refund its provider only accepted owes a check until the refund settles.</summary>
public class PaymentIntentRefundTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);

    private static PaymentIntent Captured()
    {
        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(OrderId.New()),
            42.10m,
            "EUR",
            "default",
            "psp_1",
            Now);
        intent.Capture(42.10m, Now).ShouldBeTrue();
        intent.ClearDomainEvents();
        return intent;
    }

    private static PaymentIntent Unreturned()
    {
        PaymentIntent intent = PaymentIntent.Open(PaymentIntentId.First(OrderId.New()), 42.10m, "EUR", "default", Now);
        intent.MarkUnreturned("psp_06_1");
        return intent;
    }

    [Fact]
    public void A_captured_intent_owes_a_check_once_a_refund_of_it_is_awaited()
    {
        PaymentIntent intent = Captured();
        intent.NextCheckAt.ShouldBeNull();

        intent.AwaitRefund(Now.AddMinutes(1)).ShouldBeTrue();

        intent.NextCheckAt.ShouldBe(Now.AddMinutes(1));
        intent.Status.ShouldBe(PaymentIntentStatus.Captured, "ADR-258: a refund is no status of the intent");
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_second_awaited_refund_does_not_move_the_check_already_owed()
    {
        PaymentIntent intent = Captured();
        intent.AwaitRefund(Now.AddMinutes(1)).ShouldBeTrue();

        intent.AwaitRefund(Now.AddMinutes(9)).ShouldBeFalse();

        intent.NextCheckAt.ShouldBe(Now.AddMinutes(1));
    }

    [Fact]
    public void Money_taken_in_one_step_owes_a_check_while_its_refund_is_awaited()
    {
        PaymentIntent intent = Unreturned();

        intent.AwaitRefund(Now).ShouldBeTrue();

        intent.NextCheckAt.ShouldBe(Now);
    }

    [Fact]
    public void No_other_intent_awaits_a_refund()
    {
        PaymentIntent pending = PaymentIntent.Open(PaymentIntentId.First(OrderId.New()), 1m, "EUR", "default", Now);
        PaymentIntent authorised = PaymentIntent.Authorised(
            PaymentIntentId.First(OrderId.New()),
            1m,
            "EUR",
            "default",
            "psp_1",
            Now);
        PaymentIntent declined = PaymentIntent.Declined(
            PaymentIntentId.First(OrderId.New()),
            1m,
            "EUR",
            "default",
            "card_declined",
            Now);

        pending.AwaitRefund(Now.AddHours(1)).ShouldBeFalse();
        authorised.AwaitRefund(Now).ShouldBeFalse();
        declined.AwaitRefund(Now).ShouldBeFalse();

        pending.NextCheckAt.ShouldBe(Now, "a pending intent's check is ADR-252's and is not moved");
        authorised.NextCheckAt.ShouldBeNull();
        declined.NextCheckAt.ShouldBeNull();
    }

    [Fact]
    public void A_captured_intent_with_no_refund_awaited_any_more_ends_its_check()
    {
        PaymentIntent intent = Captured();
        intent.AwaitRefund(Now).ShouldBeTrue();

        intent.StopChecking().ShouldBeTrue();

        intent.NextCheckAt.ShouldBeNull();
    }

    [Fact]
    public void Money_taken_in_one_step_that_went_back_is_declined_as_if_at_once_and_says_nothing()
    {
        PaymentIntent intent = Unreturned();
        intent.AwaitRefund(Now).ShouldBeTrue();

        intent.RecordOneStepReturn().ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Declined);
        intent.DeclineReason.ShouldBe(DeclineReasons.OneStepUnsupported);
        intent.Reference.ShouldBe("psp_06_1");
        intent.NextCheckAt.ShouldBeNull();
        intent.DomainEvents.ShouldBeEmpty("ADR-258: the saga's wait has lapsed or will, and a late decline faults");
    }

    [Fact]
    public void Only_money_not_returned_is_recorded_as_returned()
    {
        PaymentIntent captured = Captured();

        captured.RecordOneStepReturn().ShouldBeFalse();

        captured.Status.ShouldBe(PaymentIntentStatus.Captured);
    }
}
