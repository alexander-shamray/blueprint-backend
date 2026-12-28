using Common.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Payments.Application.Intents.ApplyStartResult;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Payments.Domain.Refunds.Events;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>The second unit of an authorisation (ADR-235): the provider's answer, by the intent's status.</summary>
public class ApplyStartResultHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);

    private static readonly StartResult.ActionRequired Waiting = new(
        "psp_1",
        new ProviderAction(ProviderAction.Redirect, "https://pay.invalid/1"),
        Now.AddMinutes(15));

    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;
    private readonly RecordingProvider _provider = new();
    private readonly RecordingRefunds _refunds = new();
    private readonly OneChannel _channels;

    public ApplyStartResultHandlerTests()
    {
        _intents = new RecordingIntents(_orders);
        _channels = new OneChannel(_provider);
    }

    private Task<Result> Apply(PaymentIntent intent, StartResult answer) =>
        new ApplyStartResultHandler(
                _orders,
                _intents,
                _refunds,
                _channels,
                new FixedClock(Now),
                NullLogger<ApplyStartResultHandler>.Instance)
            .HandleAsync(
                new ApplyStartResultCommand(intent.Id, answer),
                TestContext.Current.CancellationToken);

    private PaymentIntent Pending(string channel = "default")
    {
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(OrderId.New()),
            42.10m,
            "EUR",
            channel,
            Now.AddMinutes(-1));
        _intents.Seed(intent);
        return intent;
    }

    private PaymentIntent Cancelled()
    {
        PaymentIntent intent = Pending();
        intent.Cancel(Now.AddSeconds(-1));
        intent.ClearDomainEvents();
        return intent;
    }

    /// <summary>An attempt ended while its provider was asked, so its end is not said yet.</summary>
    private PaymentIntent Ended()
    {
        PaymentIntent intent = Pending();
        intent.EndAttempt(Now.AddSeconds(-1), settled: false).ShouldBeTrue();
        return intent;
    }

    private static void ShouldSayTheEndOnce(PaymentIntent intent)
    {
        intent.IsSettledAttempt.ShouldBeTrue();
        intent.DomainEvents.ShouldHaveSingleItem()
            .ShouldBe(new PaymentAttemptEndedDomainEvent(intent.Order, 1, Now));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_answer_for_an_ended_attempt_is_voided_and_then_its_end_is_said(bool awaitingCustomer)
    {
        PaymentIntent intent = Ended();
        StartResult answer = awaitingCustomer ? Waiting : new StartResult.Authorised("psp_1");

        await Apply(intent, answer);
        await Apply(intent, answer);

        _provider.Voids.ShouldHaveSingleItem().ShouldBe(new VoidRequest(intent.Id.Key, "psp_1"));
        intent.Reference.ShouldBe("psp_1");
        ShouldSayTheEndOnce(intent);
    }

    [Fact]
    public async Task A_captured_answer_for_an_ended_attempt_is_refunded_and_then_its_end_is_said()
    {
        PaymentIntent intent = Ended();

        await Apply(intent, new StartResult.Captured("psp_1"));

        _provider.Refunds.ShouldHaveSingleItem().Amount.ShouldBe(42.10m);
        _provider.Voids.ShouldBeEmpty();
        Refund row = _refunds.Added.ShouldHaveSingleItem();
        row.Status.ShouldBe(RefundStatus.Succeeded);
        row.Reason.ShouldBe(DeclineReasons.OneStepUnsupported);
        row.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PaymentRefundedDomainEvent>()
            .EndedAttempt.ShouldBe(1, "the reason of a one-step return does not say that the attempt had ended");
        ShouldSayTheEndOnce(intent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_answer_that_opened_nothing_for_an_ended_attempt_says_its_end(bool onDelivery)
    {
        PaymentIntent intent = Ended();
        StartResult answer = onDelivery ? new StartResult.OnDelivery("ord_1") : new StartResult.Declined("declined");

        await Apply(intent, answer);
        await Apply(intent, answer);

        _provider.Voids.ShouldBeEmpty();
        _provider.Refunds.ShouldBeEmpty();
        intent.DeclineReason.ShouldBe(DeclineReasons.Repriced);
        ShouldSayTheEndOnce(intent);
    }

    [Fact]
    public async Task An_ended_attempt_whose_payment_could_not_be_undone_has_not_said_its_end()
    {
        PaymentIntent voided = Ended();
        _provider.VoidFault = new PaymentProviderUnavailableException("down");
        await Should.ThrowAsync<PaymentProviderUnavailableException>(
            () => Apply(voided, new StartResult.Authorised("psp_1")));

        PaymentIntent refunded = Ended();
        _provider.RefundAnswer = new RefundResult.Accepted();
        await Should.ThrowAsync<PaymentMismatchException>(() => Apply(refunded, new StartResult.Captured("psp_1")));

        foreach (PaymentIntent intent in new[] { voided, refunded })
        {
            intent.DomainEvents.ShouldBeEmpty();
            intent.IsSettledAttempt.ShouldBeFalse("its check is still owed, and asks again");
        }
    }

    [Fact]
    public async Task An_answer_later_than_the_end_was_said_is_still_undone_and_says_nothing_more()
    {
        PaymentIntent intent = Ended();
        intent.SettleEndedAttempt(Now).ShouldBeTrue();
        intent.ClearDomainEvents();

        await Apply(intent, new StartResult.Authorised("psp_1"));

        _provider.Voids.ShouldHaveSingleItem().Reference.ShouldBe("psp_1");
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_answer_that_opened_nothing_for_a_cancelled_order_changes_nothing(bool onDelivery)
    {
        PaymentIntent intent = Cancelled();
        DateTimeOffset? owed = intent.NextCheckAt;

        await Apply(
            intent,
            onDelivery ? new StartResult.OnDelivery("ord_1") : new StartResult.Declined("card_declined"));

        intent.DomainEvents.ShouldBeEmpty();
        intent.NextCheckAt.ShouldBe(owed.ShouldNotBeNull());
    }

    [Fact]
    public async Task An_authorised_answer_authorises_the_pending_intent()
    {
        PaymentIntent intent = Pending();

        await Apply(intent, new StartResult.Authorised("psp_1"));

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentAuthorisedDomainEvent(intent.Order, "psp_1", 42.10m, "EUR", Now));
        _provider.Voids.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_declined_answer_declines_the_pending_intent()
    {
        PaymentIntent intent = Pending();

        await Apply(intent, new StartResult.Declined("card_declined"));

        intent.Status.ShouldBe(PaymentIntentStatus.Declined);
        intent.DeclineReason.ShouldBe("card_declined");
    }

    [Fact]
    public async Task An_answer_that_needs_the_customer_leaves_the_intent_pending_with_the_action()
    {
        PaymentIntent intent = Pending();

        await Apply(intent, Waiting);

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
        intent.Reference.ShouldBe("psp_1");
        intent.Action.ShouldBe(new PaymentAction(PaymentAction.Redirect, "https://pay.invalid/1", Now.AddMinutes(15)));
        intent.DomainEvents
            .ShouldHaveSingleItem("the saga waits on a verdict, and this is not one: it tells the customer alone")
            .ShouldBe(new PaymentActionRequiredDomainEvent(
                intent.Order,
                PaymentAction.Redirect,
                Now.AddMinutes(15),
                Now));
        _provider.Voids.ShouldBeEmpty("ADR-235: a payment that waits on its customer is no longer cancelled");
    }

    [Fact]
    public async Task A_start_that_took_the_money_in_one_step_is_the_verdict_and_the_capture()
    {
        // ADR-387: as the same channel's later report of the capture is.
        PaymentIntent intent = Pending();

        await Apply(intent, new StartResult.Captured("psp_1"));

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.CapturedAmount.ShouldBe(42.10m);
        intent.DomainEvents.ShouldBe(
        [
            new PaymentAuthorisedDomainEvent(intent.Order, "psp_1", 42.10m, "EUR", Now),
            new PaymentCapturedDomainEvent(intent.Order, "default", "psp_1", 42.10m, "EUR", Now)
        ]);
        _provider.Refunds.ShouldBeEmpty();
        _refunds.Added.ShouldBeEmpty();

        intent.ClearDomainEvents();
        await Apply(intent, new StartResult.Captured("psp_1"));
        intent.DomainEvents.ShouldBeEmpty("a rerun after a commit that landed finds its own answer");
    }

    [Fact]
    public async Task A_refund_that_fails_after_a_cancellation_faults_and_keeps_nothing_for_a_replay_to_find()
    {
        // The cancellation's decline is already out, so nothing is kept and a replay from the error queue asks again.
        PaymentIntent intent = Cancelled();
        _provider.RefundAnswer = new RefundResult.Accepted();

        await Should.ThrowAsync<PaymentMismatchException>(() => Apply(intent, new StartResult.Captured("psp_1")));

        intent.Status.ShouldBe(PaymentIntentStatus.Cancelled);
        intent.Reference.ShouldBeNull();
        _refunds.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_answer_applied_twice_changes_nothing_the_second_time()
    {
        PaymentIntent intent = Pending();
        await Apply(intent, new StartResult.Authorised("psp_1"));
        intent.ClearDomainEvents();

        Result second = await Apply(intent, new StartResult.Authorised("psp_1"));

        second.IsSuccess.ShouldBeTrue();
        intent.DomainEvents.ShouldBeEmpty("a second verdict is not idempotent downstream");
        _provider.Voids.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_answer_for_a_cancelled_order_is_voided_and_no_verdict_is_raised(bool awaitingCustomer)
    {
        PaymentIntent intent = Cancelled();

        await Apply(intent, awaitingCustomer ? Waiting : new StartResult.Authorised("psp_1"));

        _provider.Voids.ShouldHaveSingleItem().ShouldBe(new VoidRequest(intent.Id.Key, "psp_1"));
        intent.Status.ShouldBe(PaymentIntentStatus.Cancelled);
        intent.Reference.ShouldBe("psp_1", "so a redelivery finds the payment already undone");
        intent.UndoneStart.ShouldBe(awaitingCustomer ? null : UndoneStart.Voided);
        intent.Action.ShouldBeNull();
        intent.DomainEvents.ShouldBeEmpty("the cancellation raised the decline the saga waits on");
    }

    [Fact]
    public async Task A_captured_answer_for_a_cancelled_order_is_refunded()
    {
        PaymentIntent intent = Cancelled();

        await Apply(intent, new StartResult.Captured("psp_1"));

        // An id of its own: a caller's refund keyed by the order's id must not replay this one.
        Guid refund = RefundRequest.OneStepRefundId(intent.Order.Value);
        refund.ShouldNotBe(intent.Order.Value);
        refund.ShouldNotBe(RefundRequest.OneStepRefundId(Guid.CreateVersion7()));
        _provider.Refunds.ShouldHaveSingleItem().ShouldBe(
            new RefundRequest(refund, "psp_1", 42.10m, "EUR", DeclineReasons.OneStepUnsupported));
        _provider.Voids.ShouldBeEmpty("a void does not return money that was taken");
        intent.Reference.ShouldBe("psp_1");
        intent.UndoneStart.ShouldBe(UndoneStart.Refunded);
        intent.DomainEvents.ShouldBeEmpty();

        // ADR-258: the return is a refund of the order's, under the id its provider knows it by.
        Refund row = _refunds.Added.ShouldHaveSingleItem();
        row.Id.ShouldBe(new RefundId(refund));
        row.Status.ShouldBe(RefundStatus.Succeeded);
        row.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundedDomainEvent(intent.Order, row.Id, "default", "psp_1", 42.10m, "EUR", Now));
    }

    [Fact]
    public async Task A_declined_answer_for_a_cancelled_order_leaves_nothing_to_undo()
    {
        PaymentIntent intent = Cancelled();

        await Apply(intent, new StartResult.Declined("card_declined"));

        _provider.Voids.ShouldBeEmpty();
        _provider.Refunds.ShouldBeEmpty();
        intent.DeclineReason.ShouldBe(DeclineReasons.OrderCancelled, "the verdict already published stands");
    }

    [Fact]
    public async Task A_void_that_fails_after_a_cancellation_leaves_the_payment_to_the_redelivery()
    {
        PaymentIntent intent = Cancelled();
        _provider.VoidFault = new PaymentProviderUnavailableException("down");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(
            () => Apply(intent, new StartResult.Authorised("psp_1")));

        intent.Reference.ShouldBeNull("with no reference recorded, the redelivery starts and undoes it again");
    }

    [Fact]
    public async Task A_cancelled_intent_already_undone_is_not_undone_twice()
    {
        PaymentIntent intent = Cancelled();
        await Apply(intent, new StartResult.Authorised("psp_1"));

        await Apply(intent, new StartResult.Authorised("psp_1"));

        _provider.Voids.Count.ShouldBe(1);
    }

    [Fact]
    public async Task The_answer_goes_to_the_channel_the_intent_was_opened_on()
    {
        PaymentIntent intent = Pending("elsewhere");

        await Apply(intent, new StartResult.Captured("psp_1"));

        _channels.Asked.ShouldBe(["elsewhere"], "the default may since have moved to another provider");
    }

    [Fact]
    public async Task The_record_is_locked_before_the_intent_is_read()
    {
        PaymentIntent intent = Pending();

        await Apply(intent, new StartResult.Authorised("psp_1"));

        _orders.LockCalls.ShouldBe(1);
        _intents.GetCallsBeforeLock.ShouldBe(0, "the lock is what puts this answer before or after a cancellation");
    }

    [Fact]
    public async Task An_answer_for_an_order_with_no_intent_is_a_fault()
    {
        PaymentIntent stray = PaymentIntent.Open(PaymentIntentId.First(OrderId.New()), 1m, "EUR", "default", Now);

        await Should.ThrowAsync<InvariantViolationException>(
            () => Apply(stray, new StartResult.Authorised("psp_1")));
    }

    [Fact]
    public async Task An_answer_that_the_money_is_due_on_delivery_lets_the_order_go_ahead()
    {
        PaymentIntent intent = Pending("cash");

        await Apply(intent, new StartResult.OnDelivery("ord_1"));

        intent.Status.ShouldBe(PaymentIntentStatus.OnDelivery);
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentAuthorisedDomainEvent(intent.Order, "ord_1", 42.10m, "EUR", Now, OnDelivery: true));
    }

    [Fact]
    public async Task An_answer_due_on_delivery_for_a_cancelled_order_has_nothing_to_return()
    {
        PaymentIntent intent = Cancelled();

        (await Apply(intent, new StartResult.OnDelivery("ord_1"))).IsSuccess.ShouldBeTrue();

        intent.Status.ShouldBe(PaymentIntentStatus.Cancelled);
        intent.DomainEvents.ShouldBeEmpty();
        _provider.Voids.ShouldBeEmpty();
        _refunds.Added.ShouldBeEmpty();
    }
}
