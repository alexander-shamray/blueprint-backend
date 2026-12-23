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

    private Task<Result<StartApplied>> Apply(PaymentIntent intent, StartResult answer) =>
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
            PaymentIntentId.First(OrderId.New()), 42.10m, "EUR", channel, Now.AddMinutes(-1));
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
                intent.Order, PaymentAction.Redirect, Now.AddMinutes(15), Now));
        _provider.Voids.ShouldBeEmpty("ADR-235: a payment that waits on its customer is no longer cancelled");
    }

    [Fact]
    public async Task A_start_that_took_the_money_in_one_step_is_refunded_in_full_and_declined()
    {
        // Recorded as authorised, a later cancellation would send a void and leave the money with the provider.
        PaymentIntent intent = Pending();

        await Apply(intent, new StartResult.Captured("psp_1"));

        // An id of its own, the same on a retry: a caller's refund keyed by the order's id must not replay this one.
        Guid refund = RefundRequest.OneStepRefundId(intent.Order.Value);
        refund.ShouldNotBe(intent.Order.Value);
        refund.ShouldBe(RefundRequest.OneStepRefundId(intent.Order.Value));
        refund.ShouldNotBe(RefundRequest.OneStepRefundId(Guid.CreateVersion7()));
        _provider.Refunds.ShouldHaveSingleItem().ShouldBe(
            new RefundRequest(refund, "psp_1", 42.10m, "EUR", DeclineReasons.OneStepUnsupported));
        _provider.Voids.ShouldBeEmpty();
        intent.Status.ShouldBe(PaymentIntentStatus.Declined);
        intent.DeclineReason.ShouldBe(DeclineReasons.OneStepUnsupported);

        // ADR-258: the return is a refund of the order's, under the id its provider knows it by.
        Refund row = _refunds.Added.ShouldHaveSingleItem();
        row.Id.ShouldBe(new RefundId(refund));
        row.Status.ShouldBe(RefundStatus.Succeeded);
        row.Reason.ShouldBe(DeclineReasons.OneStepUnsupported);
        row.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundedDomainEvent(intent.Order, row.Id, "default", "psp_1", 42.10m, "EUR", Now));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_one_step_refund_that_did_not_succeed_is_kept_unreturned_and_left_to_fault(bool refused)
    {
        // Accepted is not returned, and refused is money kept: both are for a person, and a recorded decline
        // would tell the saga nothing was charged. ADR-246: committed, so a cancellation finds the money.
        PaymentIntent intent = Pending();
        _provider.RefundAnswer = refused
            ? new RefundResult.Declined("refund_window_closed")
            : new RefundResult.Accepted();

        Result<StartApplied> applied = await Apply(intent, new StartResult.Captured("psp_1"));

        applied.IsSuccess.ShouldBeTrue("a failed result would roll the unit back");
        applied.Value.Unreturned.ShouldNotBeNull().ShouldContain("psp_1");
        applied.Value.Unreturned.ShouldContain(refused ? "refused: refund_window_closed" : "pending");
        intent.Status.ShouldBe(PaymentIntentStatus.Unreturned);
        intent.Reference.ShouldBe("psp_1");
        intent.DomainEvents.ShouldBeEmpty();

        // ADR-258: the row says which, and only a refund still in flight owes a check.
        Refund row = _refunds.Added.ShouldHaveSingleItem();
        row.Status.ShouldBe(refused ? RefundStatus.Failed : RefundStatus.Accepted);
        intent.NextCheckAt.ShouldBe(refused ? null : Now);

        if (refused)
        {
            row.DomainEvents
                .ShouldHaveSingleItem()
                .ShouldBe(new PaymentRefundFailedDomainEvent(intent.Order, row.Id, "refund_window_closed", Now));
        }
    }

    [Fact]
    public async Task A_rerun_of_the_unit_after_its_commit_landed_still_hands_back_the_fault()
    {
        // The execution strategy reruns the unit alone when a commit that landed is reported as failed.
        PaymentIntent intent = Pending();
        intent.HoldUnreturned("psp_1");

        Result<StartApplied> applied = await Apply(intent, new StartResult.Captured("psp_1"));

        applied.Value.Unreturned.ShouldNotBeNull().ShouldContain("psp_1");
        _provider.Refunds.ShouldBeEmpty("the money is a person's now, and nothing here asks again");
        intent.Status.ShouldBe(PaymentIntentStatus.Unreturned);
    }

    [Fact]
    public async Task A_recorded_answer_leaves_its_caller_nothing_to_raise()
    {
        PaymentIntent intent = Pending();

        Result<StartApplied> applied = await Apply(intent, new StartResult.Captured("psp_1"));

        applied.Value.Unreturned.ShouldBeNull();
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
        intent.Action.ShouldBeNull();
        intent.DomainEvents.ShouldBeEmpty("the cancellation raised the decline the saga waits on");
    }

    [Fact]
    public async Task A_captured_answer_for_a_cancelled_order_is_refunded()
    {
        PaymentIntent intent = Cancelled();

        await Apply(intent, new StartResult.Captured("psp_1"));

        _provider.Refunds.ShouldHaveSingleItem().Reference.ShouldBe("psp_1");
        _provider.Voids.ShouldBeEmpty("a void does not return money that was taken");
        intent.Reference.ShouldBe("psp_1");
        intent.DomainEvents.ShouldBeEmpty();
        _refunds.Added.ShouldHaveSingleItem().Status.ShouldBe(RefundStatus.Succeeded);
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
