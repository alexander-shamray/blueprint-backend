using Common.Domain;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Domain.Tests;

public class PaymentIntentTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddMinutes(1);

    private static readonly PaymentAction Redirect =
        new(PaymentAction.Redirect, "https://pay.invalid/one", Now.AddMinutes(15));

    [Fact]
    public void Authorised_records_the_reference_and_raises_the_authorisation()
    {
        OrderId order = OrderId.New();

        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(order), 42.10m, "EUR", "default", "psp_1", Now);

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
        intent.Reference.ShouldBe("psp_1");
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentAuthorisedDomainEvent(order, "psp_1", 42.10m, "EUR", Now));
    }

    [Fact]
    public void Declined_records_the_reason_and_raises_the_decline()
    {
        OrderId order = OrderId.New();

        PaymentIntent intent = PaymentIntent.Declined(
            PaymentIntentId.First(order), 42.10m, "EUR", "default", "card_declined", Now);

        intent.Status.ShouldBe(PaymentIntentStatus.Declined);
        intent.Reference.ShouldBeNull();
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentDeclinedDomainEvent(order, "card_declined", Now));
    }

    [Fact]
    public void An_authorisation_needs_a_reference_and_a_decline_a_reason()
    {
        Should.Throw<DomainException>(() => PaymentIntent.Authorised(
            PaymentIntentId.First(OrderId.New()), 1m, "EUR", "default", " ", Now));
        Should.Throw<DomainException>(() => PaymentIntent.Declined(
            PaymentIntentId.First(OrderId.New()), 1m, "EUR", "default", "", Now));

        Should.Throw<DomainException>(() => Pending().Authorise(" ", Later));
        Should.Throw<DomainException>(() => Pending().Decline("", Later));
        Should.Throw<DomainException>(() => Pending().RequireAction(" ", Redirect, Later));
    }

    [Fact]
    public void An_intent_names_and_keeps_its_channel()
    {
        PaymentIntent.Authorised(
            PaymentIntentId.First(OrderId.New()), 1m, "EUR", "second", "psp_1", Now).Channel.ShouldBe("second");
        PaymentIntent.Declined(
            PaymentIntentId.First(OrderId.New()), 1m, "EUR", "second", "card_declined", Now).Channel.ShouldBe("second");
        PaymentIntent.Open(PaymentIntentId.First(OrderId.New()), 1m, "EUR", "second", Now).Channel.ShouldBe("second");

        Should.Throw<DomainException>(() => PaymentIntent.Authorised(
            PaymentIntentId.First(OrderId.New()), 1m, "EUR", " ", "psp_1", Now));
        Should.Throw<DomainException>(() => PaymentIntent.Declined(
            PaymentIntentId.First(OrderId.New()), 1m, "EUR", "", "card_declined", Now));
        Should.Throw<DomainException>(() => PaymentIntent.Open(
            PaymentIntentId.First(OrderId.New()), 1m, "EUR", "", Now));
    }

    [Fact]
    public void An_opened_intent_is_pending_and_raises_nothing()
    {
        PaymentIntent intent = Pending();

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
        intent.Reference.ShouldBeNull();
        intent.Action.ShouldBeNull();
        intent.DomainEvents.ShouldBeEmpty("no verdict exists yet, and the saga waits on a verdict");
    }

    [Fact]
    public void A_pending_intent_that_needs_its_customer_keeps_the_action()
    {
        PaymentIntent intent = Pending();

        intent.RequireAction("psp_1", Redirect, Later).ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
        intent.Reference.ShouldBe("psp_1");
        intent.Action.ShouldBe(Redirect);
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(
                new PaymentActionRequiredDomainEvent(intent.Order, PaymentAction.Redirect, Redirect.ExpiresAt, Later),
                "the customer is told the kind and the expiry, never the value");
    }

    [Fact]
    public void An_action_is_asked_for_once()
    {
        PaymentIntent intent = Pending();
        intent.RequireAction("psp_1", Redirect, Later);
        intent.ClearDomainEvents();

        intent
            .RequireAction("psp_2", new PaymentAction(PaymentAction.Display, "CODE", Now.AddMinutes(5)), Later)
            .ShouldBeFalse();

        intent.Reference.ShouldBe("psp_1");
        intent.Action.ShouldBe(Redirect);
        intent.DomainEvents.ShouldBeEmpty("the customer was told once");
    }

    [Fact]
    public void Authorising_clears_the_action_and_raises_the_verdict()
    {
        PaymentIntent intent = Pending();
        intent.RequireAction("psp_1", Redirect, Now);
        intent.ClearDomainEvents();

        intent.Authorise("psp_1", Later).ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
        intent.Action.ShouldBeNull("a bearer value is kept no longer than it can be used");
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentAuthorisedDomainEvent(intent.Order, "psp_1", 42.10m, "EUR", Later));
    }

    [Fact]
    public void Declining_clears_the_action_and_raises_the_verdict()
    {
        PaymentIntent intent = Pending();
        intent.RequireAction("psp_1", Redirect, Now);
        intent.ClearDomainEvents();

        intent.Decline("card_declined", Later).ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Declined);
        intent.DeclineReason.ShouldBe("card_declined");
        intent.Action.ShouldBeNull();
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentDeclinedDomainEvent(intent.Order, "card_declined", Later));
    }

    [Fact]
    public void Cancelling_a_pending_intent_raises_a_decline_for_the_cancellation()
    {
        PaymentIntent intent = Pending();
        intent.RequireAction("psp_1", Redirect, Now);
        intent.ClearDomainEvents();

        intent.Cancel(Later).ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Cancelled);
        intent.DeclineReason.ShouldBe(DeclineReasons.OrderCancelled);
        intent.Reference.ShouldBe("psp_1", "the reference says what was cancelled at the provider");
        intent.Action.ShouldBeNull();
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentDeclinedDomainEvent(intent.Order, DeclineReasons.OrderCancelled, Later));
    }

    [Theory]
    [InlineData(PaymentIntentStatus.Authorised)]
    [InlineData(PaymentIntentStatus.Declined)]
    [InlineData(PaymentIntentStatus.Cancelled)]
    [InlineData(PaymentIntentStatus.Unreturned)]
    public void A_second_report_of_an_outcome_changes_nothing_and_raises_nothing(PaymentIntentStatus settled)
    {
        PaymentIntent intent = Settled(settled);
        string? reference = intent.Reference;
        string? reason = intent.DeclineReason;
        intent.ClearDomainEvents();

        intent.Authorise("psp_late", Later).ShouldBeFalse();
        intent.Decline("late", Later).ShouldBeFalse();
        intent.Cancel(Later).ShouldBeFalse();
        intent.RequireAction("psp_late", Redirect, Later).ShouldBeFalse();

        intent.Status.ShouldBe(settled);
        intent.Reference.ShouldBe(reference);
        intent.DeclineReason.ShouldBe(reason);
        intent.Action.ShouldBeNull();
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_cancelled_intent_records_the_reference_it_settled_once()
    {
        PaymentIntent intent = Pending();
        intent.Cancel(Later);
        intent.ClearDomainEvents();

        intent.RecordSettledReference("psp_1").ShouldBeTrue();
        intent.RecordSettledReference("psp_2").ShouldBeFalse();

        intent.Reference.ShouldBe("psp_1");
        intent.Status.ShouldBe(PaymentIntentStatus.Cancelled);
        intent.DomainEvents.ShouldBeEmpty("the cancellation already raised the verdict");
    }

    [Fact]
    public void A_capture_after_the_void_is_reported_for_an_authorised_intent_alone()
    {
        PaymentIntent authorised = PaymentIntent.Authorised(
            PaymentIntentId.First(OrderId.New()), 42.10m, "EUR", "default", "psp_1", Now);
        authorised.ClearDomainEvents();

        authorised.ReportCapturedAfterVoid(Later).ShouldBeTrue();

        authorised.Status.ShouldBe(PaymentIntentStatus.Authorised);
        authorised.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentReportedAfterCancellationDomainEvent(authorised.Order, "psp_1", Later));

        PaymentIntent pending = Pending();
        pending.ReportCapturedAfterVoid(Later).ShouldBeFalse();
        pending.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Money_not_returned_keeps_its_reference_and_raises_no_verdict()
    {
        // ADR-246: a decline would say nothing was charged.
        PaymentIntent intent = Pending();

        intent.HoldUnreturned("psp_1").ShouldBeTrue();
        intent.HoldUnreturned("psp_2").ShouldBeFalse();

        intent.Status.ShouldBe(PaymentIntentStatus.Unreturned);
        intent.Reference.ShouldBe("psp_1");
        intent.DeclineReason.ShouldBeNull();
        intent.DomainEvents.ShouldBeEmpty();
        Should.Throw<DomainException>(() => Pending().HoldUnreturned(" "));
    }

    [Theory]
    [InlineData(PaymentIntentStatus.Authorised)]
    [InlineData(PaymentIntentStatus.Declined)]
    [InlineData(PaymentIntentStatus.Cancelled)]
    public void Only_a_pending_intent_is_held_unreturned(PaymentIntentStatus settled)
    {
        PaymentIntent intent = Settled(settled);

        intent.HoldUnreturned("psp_2").ShouldBeFalse();

        intent.Status.ShouldBe(settled);
    }

    [Fact]
    public void Only_a_cancelled_intent_records_a_settled_reference()
    {
        Pending().RecordSettledReference("psp_1").ShouldBeFalse();
        Settled(PaymentIntentStatus.Declined).RecordSettledReference("psp_1").ShouldBeFalse();
    }

    [Fact]
    public void An_action_of_an_unknown_kind_is_refused()
    {
        Should.Throw<DomainException>(() => new PaymentAction("iframe", "x", Now));
        Should.Throw<DomainException>(() => new PaymentAction(PaymentAction.Redirect, " ", Now));
        Should.Throw<DomainException>(
            () => new PaymentAction(PaymentAction.Display, new string('x', PaymentAction.MaxValueLength + 1), Now));

        new PaymentAction(PaymentAction.Display, new string('x', PaymentAction.MaxValueLength), Now)
            .Value.Length.ShouldBe(PaymentAction.MaxValueLength);
    }

    [Fact]
    public void An_action_prints_without_its_value()
    {
        string printed = Redirect.ToString();

        printed.ShouldNotContain("pay.invalid");
        printed.ShouldContain(PaymentAction.Redirect, Case.Sensitive, "the kind is no bearer value");
    }

    private static PaymentIntent Pending() => PaymentIntent.Open(
        PaymentIntentId.First(OrderId.New()), 42.10m, "EUR", "default", Now);

    private static PaymentIntent Settled(PaymentIntentStatus status)
    {
        PaymentIntent intent = Pending();

        _ = status switch
        {
            PaymentIntentStatus.Authorised => intent.Authorise("psp_1", Now),
            PaymentIntentStatus.Declined => intent.Decline("card_declined", Now),
            PaymentIntentStatus.Cancelled => intent.Cancel(Now),
            PaymentIntentStatus.Unreturned => intent.HoldUnreturned("psp_1"),
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };

        return intent;
    }
}
