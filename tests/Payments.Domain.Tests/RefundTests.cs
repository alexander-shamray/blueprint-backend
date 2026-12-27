using Common.Domain;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Payments.Domain.Refunds.Events;
using Shouldly;
using Xunit;

namespace Payments.Domain.Tests;

public class RefundTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);

    private static Refund Accepted(OrderId order, RefundId id, decimal amount = 10m) =>
        Refund.Requested(id, PaymentIntentId.First(order), "psp_1", amount, "EUR", "goodwill", Now);

    [Fact]
    public void A_void_of_an_authorised_intent_is_keyed_by_its_order_and_raises_the_refund()
    {
        OrderId order = OrderId.New();
        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(order),
            42.10m,
            "EUR",
            "default",
            "psp_1",
            Now.AddMinutes(-5));

        Refund refund = Refund.Voided(intent, Now);

        refund.Id.ShouldBe(new RefundId(order.Value), "ADR-258: a void keeps the key its row always had");
        refund.Order.ShouldBe(order);
        refund.Kind.ShouldBe(RefundKind.Void);
        refund.Status.ShouldBe(RefundStatus.Succeeded);
        refund.Reference.ShouldBe("psp_1");
        refund.Amount.ShouldBe(42.10m);
        refund.Currency.ShouldBe("EUR");
        refund.Reason.ShouldBe(DeclineReasons.OrderCancelled);
        refund.RequestedAt.ShouldBe(Now);
        refund.SettledAt.ShouldBe(Now);
        refund.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundedDomainEvent(order, refund.Id, "default", "psp_1", 42.10m, "EUR", Now));
    }

    [Fact]
    public void A_void_is_not_the_record_of_a_captured_or_a_declined_intent()
    {
        PaymentIntent captured = PaymentIntent.Authorised(
            PaymentIntentId.First(OrderId.New()),
            42.10m,
            "EUR",
            "default",
            "psp_2",
            Now);
        captured.Capture(42.10m, Now).ShouldBeTrue();
        PaymentIntent declined = PaymentIntent.Declined(
            PaymentIntentId.First(OrderId.New()),
            42.10m,
            "EUR",
            "default",
            "card_declined",
            Now);

        Should.Throw<DomainException>(() => Refund.Voided(captured, Now));
        Should.Throw<DomainException>(
            () => Refund.Voided(declined, Now),
            "ADR-047: PaymentRefunded means money moved back");
    }

    [Fact]
    public void A_requested_refund_is_accepted_and_says_nothing_until_it_settles()
    {
        OrderId order = OrderId.New();
        RefundId id = RefundId.New();

        Refund refund = Refund.Requested(id, PaymentIntentId.First(order), "psp_1", 12.50m, "EUR", "goodwill", Now);

        refund.Id.ShouldBe(id);
        refund.Order.ShouldBe(order);
        refund.Kind.ShouldBe(RefundKind.Refund);
        refund.Status.ShouldBe(RefundStatus.Accepted);
        refund.Amount.ShouldBe(12.50m);
        refund.Reason.ShouldBe("goodwill");
        refund.RequestedAt.ShouldBe(Now);
        refund.SettledAt.ShouldBeNull();
        refund.FailureReason.ShouldBeNull();
        refund.AwaitsAnswer.ShouldBeFalse("only one saved before its provider is asked waits for it");
        refund.DomainEvents.ShouldBeEmpty("ADR-258: PaymentRefunded is for money that went back");
    }

    [Theory]
    [InlineData("answered")]
    [InlineData("succeeded")]
    [InlineData("failed")]
    public void A_refund_saved_before_its_provider_is_asked_waits_until_any_answer(string answer)
    {
        Refund refund = Refund.Requested(
            RefundId.New(),
            PaymentIntentId.First(OrderId.New()),
            "psp_1",
            1m,
            "EUR",
            "goodwill",
            Now,
            awaitsAnswer: true);
        refund.AwaitsAnswer.ShouldBeTrue();

        if (answer == "succeeded")
            refund.Succeed("default", Now).ShouldBeTrue();
        else if (answer == "failed")
            refund.Fail("refused", Now).ShouldBeTrue();
        else
            refund.Answered();

        refund.AwaitsAnswer.ShouldBeFalse();
    }

    [Fact]
    public void A_refund_that_succeeds_raises_PaymentRefunded_once_with_its_own_id_and_amount()
    {
        OrderId order = OrderId.New();
        RefundId id = RefundId.New();
        Refund refund = Accepted(order, id, 12.50m);
        DateTimeOffset settled = Now.AddMinutes(3);

        refund.Succeed("default", settled).ShouldBeTrue();
        refund
            .Succeed("default", settled.AddMinutes(1))
            .ShouldBeFalse("the second report of an outcome changes nothing");

        refund.Status.ShouldBe(RefundStatus.Succeeded);
        refund.SettledAt.ShouldBe(settled);
        refund.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundedDomainEvent(order, id, "default", "psp_1", 12.50m, "EUR", settled));
    }

    [Fact]
    public void A_refund_that_succeeds_says_the_channel_it_was_settled_under_and_the_lines_it_was_asked_for()
    {
        RefundLine line = new(Guid.CreateVersion7(), 1.5m, 10m);
        Refund refund = Refund.Requested(
            RefundId.New(),
            PaymentIntentId.First(OrderId.New()),
            "psp_1",
            12.50m,
            "EUR",
            "goods_returned",
            Now,
            [line]);

        refund.Lines.ShouldBe([line]);
        refund.Succeed("wallet", Now).ShouldBeTrue();

        PaymentRefundedDomainEvent raised = refund.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentRefundedDomainEvent>();
        raised.Channel.ShouldBe("wallet");
        raised.Lines.ShouldBe([line]);
    }

    [Fact]
    public void A_void_says_the_channel_its_payment_was_opened_on()
    {
        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(OrderId.New()),
            42.10m,
            "EUR",
            "wallet",
            "psp_1",
            Now);

        Refund.Voided(intent, Now).DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentRefundedDomainEvent>()
            .Channel.ShouldBe("wallet");
    }

    [Fact]
    public void A_refund_that_fails_raises_PaymentRefundFailed_once_with_its_reason()
    {
        OrderId order = OrderId.New();
        RefundId id = RefundId.New();
        Refund refund = Accepted(order, id);
        DateTimeOffset settled = Now.AddMinutes(3);

        refund.Fail("refund_window_closed", settled).ShouldBeTrue();
        refund.Fail("another", settled.AddMinutes(1)).ShouldBeFalse();

        refund.Status.ShouldBe(RefundStatus.Failed);
        refund.SettledAt.ShouldBe(settled);
        refund.FailureReason.ShouldBe("refund_window_closed");
        refund.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundFailedDomainEvent(order, id, "refund_window_closed", settled));
    }

    [Fact]
    public void A_settled_refund_takes_no_other_outcome()
    {
        Refund succeeded = Accepted(OrderId.New(), RefundId.New());
        succeeded.Succeed("default", Now).ShouldBeTrue();
        Refund failed = Accepted(OrderId.New(), RefundId.New());
        failed.Fail("refused", Now).ShouldBeTrue();

        succeeded.Fail("late", Now).ShouldBeFalse();
        failed.Succeed("default", Now).ShouldBeFalse();

        succeeded.Status.ShouldBe(RefundStatus.Succeeded);
        failed.Status.ShouldBe(RefundStatus.Failed);
        succeeded.DomainEvents.Count.ShouldBe(1);
        failed.DomainEvents.Count.ShouldBe(1);
    }

    [Fact]
    public void A_refund_of_less_than_nothing_is_no_refund()
    {
        Should.Throw<DomainException>(
            () => Refund.Requested(
                RefundId.New(),
                PaymentIntentId.First(OrderId.New()),
                "psp_1",
                -0.01m,
                "EUR",
                "goodwill",
                Now));

        // A one-step channel may take a total of nothing (ADR-234); the wire refuses it for a command.
        Refund.Requested(RefundId.New(), PaymentIntentId.First(OrderId.New()), "psp_1", 0m, "EUR", "goodwill", Now)
            .Amount.ShouldBe(0m);
    }

    [Fact]
    public void A_refund_names_its_payment_and_its_reason()
    {
        Should.Throw<DomainException>(
            () => Refund.Requested(
                RefundId.New(),
                PaymentIntentId.First(OrderId.New()),
                " ",
                1m,
                "EUR",
                "goodwill",
                Now));
        Should.Throw<DomainException>(
            () => Refund.Requested(RefundId.New(), PaymentIntentId.First(OrderId.New()), "psp_1", 1m, "EUR", " ", Now));
        Should.Throw<DomainException>(() => Accepted(OrderId.New(), RefundId.New()).Fail(" ", Now));
    }

    [Fact]
    public void What_is_refundable_is_what_was_captured_less_every_refund_that_has_not_failed()
    {
        OrderId order = OrderId.New();
        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(order),
            42.10m,
            "EUR",
            "default",
            "psp_1",
            Now);
        intent.Capture(40m, Now).ShouldBeTrue();

        Refund accepted = Accepted(order, RefundId.New(), 10m);
        Refund succeeded = Accepted(order, RefundId.New(), 5m);
        succeeded.Succeed("default", Now).ShouldBeTrue();
        Refund failed = Accepted(order, RefundId.New(), 20m);
        failed.Fail("refused", Now).ShouldBeTrue();

        Refund.Refundable(intent, []).ShouldBe(40m);
        Refund.Refundable(intent, [accepted, succeeded, failed])
            .ShouldBe(25m, "an accepted refund is money on its way, and a failed one never left");
    }

    [Fact]
    public void Nothing_is_refundable_of_a_payment_that_was_not_captured_and_a_void_never_counts()
    {
        OrderId order = OrderId.New();
        PaymentIntent authorised = PaymentIntent.Authorised(
            PaymentIntentId.First(order),
            42.10m,
            "EUR",
            "default",
            "psp_1",
            Now);
        Refund voided = Refund.Voided(authorised, Now);

        Refund.Refundable(authorised, [voided]).ShouldBe(0m);

        PaymentIntent captured = PaymentIntent.Authorised(
            PaymentIntentId.First(order),
            42.10m,
            "EUR",
            "default",
            "psp_1",
            Now);
        captured.Capture(42.10m, Now).ShouldBeTrue();

        Refund.Refundable(captured, [voided]).ShouldBe(42.10m, "a void released a hold; it returned no money taken");
    }
}
