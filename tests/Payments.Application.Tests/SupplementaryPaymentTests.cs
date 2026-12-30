using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Payments.Application.Intents.CapturePayment;
using Payments.Application.Intents.OpenPayment;
using Payments.Application.Intents.TakeCapture;
using Payments.Application.Orders;
using Payments.Application.Orders.CloseSupplement;
using Payments.Application.Orders.RecordOrderAmended;
using Payments.Application.Orders.RecordOrderCancelled;
using Payments.Application.Orders.RecordOrderDispatched;
using Payments.Application.Orders.RecordSupplement;
using Payments.Application.Provider;
using Payments.Application.Refunds;
using Payments.Application.Refunds.AskSavedRefund;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-372: an order with supplements is opened, captured, amended, closed and cancelled payment by payment.
/// </summary>
public sealed class SupplementaryPaymentTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;
    private readonly RecordingRefunds _refunds;
    private readonly RecordingProvider _provider = new();
    private readonly OrderId _order = OrderId.New();
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();

    public SupplementaryPaymentTests()
    {
        _intents = new RecordingIntents(_orders);
        _refunds = new RecordingRefunds(_orders);
        _orders.Record = new PaymentOrderRecord(
            _order,
            Guid.CreateVersion7(),
            40m,
            "EUR",
            Now.AddHours(-1),
            null,
            AuthorisationAmount: 45m);
    }

    public void Dispose() => _services.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private OneChannel Channels => new(_provider, missing: "dropped", withdrawn: "retiring");

    private PaymentIntentId Payment(int sequence) => new(_order, sequence);

    /// <summary>A payment held; a supplement is applied unless <paramref name="applied"/> is false.</summary>
    private PaymentIntent Authorised(int sequence, decimal amount, bool applied = true)
    {
        if (sequence > 0 && applied)
            _orders.ApplySupplementAsync(Payment(sequence), 1, Ct);


        PaymentIntent intent = PaymentIntent.Authorised(
            Payment(sequence),
            amount,
            "EUR",
            "default",
            $"psp_{sequence}",
            Now.AddMinutes(-30));
        intent.ClearDomainEvents();
        _intents.Seed(intent);
        return intent;
    }

    private PaymentIntent Captured(int sequence, decimal amount)
    {
        PaymentIntent intent = Authorised(sequence, amount);
        intent.Capture(amount, Now.AddMinutes(-10)).ShouldBeTrue();
        intent.ClearDomainEvents();
        return intent;
    }

    private void Total(decimal total) => _orders.Record = _orders.Record! with { TotalAmount = total };

    private Task<Result<OpenedPayment>> OpenAsync(decimal amount, int sequence = 1) =>
        new OpenPaymentHandler(_orders, _intents, Channels, new FixedClock(Now)).HandleAsync(
            new OpenPaymentCommand(Payment(sequence), amount, "EUR"),
            Ct);

    private Task<Result> AcceptAsync(int sequence, decimal amount) =>
        new RecordSupplementHandler(_orders).HandleAsync(
            new RecordSupplementCommand(_order.Value, sequence, amount, "EUR"),
            Ct);

    private Task CloseAsync(int sequence) =>
        new OrderAmendmentClosedHandler(
                new LoopingDispatcher(command => command is AskSavedRefundCommand ask
                    ? Asker().HandleAsync(ask, Ct)
                    : Closer().HandleAsync((CloseSupplementCommand)command, Ct)))
            .HandleAsync(
                new OrderAmendmentClosed
                {
                    MessageId = Guid.CreateVersion7(),
                    CorrelationId = _order.Value,
                    OccurredAt = Now,
                    OrderId = _order.Value,
                    ProposalId = Guid.CreateVersion7(),
                    Outcome = "declined",
                    SupplementSequence = sequence
                },
                Ct);

    private CloseSupplementHandler Closer() => new(_orders, _intents, _refunds, Channels, new FixedClock(Now));

    [Fact]
    public async Task An_accepted_supplement_is_opened_beside_the_first_payment_under_a_key_of_its_own()
    {
        Authorised(0, 45m);
        await AcceptAsync(1, 5m);

        Result<OpenedPayment> opened = await OpenAsync(5m);

        StartRequest start = opened.Value.Start.ShouldNotBeNull();
        start.Payment.ShouldBe(Payment(1).Key);
        start.IdempotencyKey.ShouldBe($"start:{_order.Value}-1");
        start.PayerId.ShouldBe(_orders.Record!.CustomerId!.Value, "the payer is the record's (ADR-028)");
        PaymentIntent added = _intents.Added.ShouldHaveSingleItem();
        added.Id.ShouldBe(Payment(1));
        added.Status.ShouldBe(PaymentIntentStatus.Pending);
        added.Amount.ShouldBe(5m);
        _provider.CapabilityReads.ShouldBe(0, "a supplement has no margin to hold (ADR-315)");
    }

    [Theory]
    [InlineData("cash", null)]
    [InlineData("dropped", DeclineReasons.ChannelUnknown)]
    [InlineData("retiring", DeclineReasons.ChannelUnknown)]
    public async Task A_supplement_is_opened_on_the_channel_its_order_named(string channel, string? declined)
    {
        _orders.Record = _orders.Record! with { Channel = channel };
        await AcceptAsync(1, 5m);

        Result<OpenedPayment> opened = await OpenAsync(5m);

        (opened.Value.Start is null).ShouldBe(declined is not null);
        PaymentIntent added = _intents.Added.ShouldHaveSingleItem();
        added.Channel.ShouldBe(channel);
        added.DeclineReason.ShouldBe(declined);
    }

    [Fact]
    public async Task A_supplement_nobody_is_known_to_have_accepted_is_a_wait()
    {
        await Should.ThrowAsync<Payments.Application.Intents.PaymentOrderNotYetKnownException>(() => OpenAsync(5m));

        _intents.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_supplement_for_other_money_than_was_accepted_is_a_fault()
    {
        await AcceptAsync(1, 5m);

        await Should.ThrowAsync<PaymentMismatchException>(() => OpenAsync(6m));

        _intents.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_supplement_asked_for_again_is_the_same_payment()
    {
        await AcceptAsync(1, 5m);
        await OpenAsync(5m);

        (await OpenAsync(5m)).Value.Start.ShouldNotBeNull().Payment.ShouldBe(Payment(1).Key);

        _intents.Added.ShouldHaveSingleItem();
        await Should.ThrowAsync<PaymentMismatchException>(() => OpenAsync(45m));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_supplement_whose_proposal_closed_is_declined_whichever_event_came_first(bool acceptedFirst)
    {
        if (acceptedFirst)
            await AcceptAsync(1, 5m);
        await CloseAsync(1);
        if (!acceptedFirst)
            await AcceptAsync(1, 5m);

        (await OpenAsync(5m)).Value.Start.ShouldBeNull();

        PaymentIntent declined = _intents.Added.ShouldHaveSingleItem();
        declined.Status.ShouldBe(PaymentIntentStatus.Declined);
        declined.DeclineReason.ShouldBe(DeclineReasons.ProposalClosed);
    }

    [Fact]
    public async Task A_supplement_of_a_cancelled_order_is_declined()
    {
        _orders.Record = _orders.Record! with { CancelledAt = Now };

        (await OpenAsync(5m)).Value.Start.ShouldBeNull();

        _intents.Added.ShouldHaveSingleItem().DeclineReason.ShouldBe(DeclineReasons.OrderCancelled);
    }

    [Fact]
    public async Task A_closed_proposal_voids_its_supplement_and_leaves_the_first_payment()
    {
        PaymentIntent first = Authorised(0, 45m);
        Authorised(1, 5m);

        await CloseAsync(1);
        await CloseAsync(1);

        _provider.Voids.ShouldHaveSingleItem().ShouldBe(new VoidRequest(Payment(1).Key, "psp_1"));
        _provider.Voids[0].IdempotencyKey.ShouldBe($"void:{_order.Value}-1");
        Refund row = _refunds.Added.ShouldHaveSingleItem();
        row.Payment.ShouldBe(Payment(1));
        row.Reason.ShouldBe(DeclineReasons.ProposalClosed);
        first.Status.ShouldBe(PaymentIntentStatus.Authorised);
    }

    [Fact]
    public async Task A_despatch_takes_each_supplement_whole_and_the_rest_from_the_first()
    {
        PaymentIntent first = Authorised(0, 45m);
        PaymentIntent second = Authorised(1, 5m);
        PaymentIntent third = Authorised(2, 7m);
        PaymentIntent released = Authorised(3, 9m);
        await CloseAsync(3);
        Total(55m);

        (await DespatchAsync()).IsSuccess.ShouldBeTrue();

        first.CapturedAmount.ShouldBe(43m);
        second.CapturedAmount.ShouldBe(5m);
        third.CapturedAmount.ShouldBe(7m);
        released.Status.ShouldBe(PaymentIntentStatus.Authorised, "it was voided with its proposal");
        released.CaptureFailedAt.ShouldBeNull();
        _provider.Captures.Select(c => c.IdempotencyKey).ShouldBe(
        [
            $"capture:{_order.Value}",
            $"capture:{_order.Value}-1",
            $"capture:{_order.Value}-2"
        ]);
    }

    [Fact]
    public async Task A_total_below_the_supplements_cuts_the_newest_first()
    {
        PaymentIntent first = Authorised(0, 45m);
        PaymentIntent second = Authorised(1, 5m);
        PaymentIntent third = Authorised(2, 7m);
        Total(8m);

        await DespatchAsync();

        first.CapturedAmount.ShouldBe(0m);
        second.CapturedAmount.ShouldBe(5m);
        third.CapturedAmount.ShouldBe(3m);
    }

    [Fact]
    public async Task A_supplement_not_yet_applied_is_no_part_of_what_a_despatch_takes()
    {
        // A despatch closes the proposal, so a share taken from the supplement would go back with it.
        PaymentIntent first = Authorised(0, 45m);
        PaymentIntent second = Authorised(1, 5m, applied: false);

        await DespatchAsync();
        await CloseAsync(1);

        first.CapturedAmount.ShouldBe(40m, "the whole of what was ordered");
        second.CapturedAmount.ShouldBeNull();
        _provider.Voids.ShouldHaveSingleItem().Payment.ShouldBe(Payment(1).Key);
        _provider.Refunds.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_supplement_applied_after_the_despatch_is_taken_then()
    {
        PaymentIntent first = Authorised(0, 40m);
        PaymentIntent second = Authorised(1, 5m, applied: false);
        await DespatchAsync();

        await AmendAsync(1, 45m, supplement: 1);
        await AmendAsync(1, 45m, supplement: 1);

        first.CapturedAmount.ShouldBe(40m);
        second.CapturedAmount.ShouldBe(5m);
        _provider.Captures.Count.ShouldBe(2);
        _provider.Refunds.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_supplement_applied_after_a_later_total_takes_no_more_than_the_order_still_owes()
    {
        PaymentIntent first = Authorised(0, 100m);
        PaymentIntent second = Authorised(1, 20m, applied: false);
        Total(100m);
        await DespatchAsync();
        await AmendAsync(3, 105m);

        await AmendAsync(2, 120m, supplement: 1);

        second.CapturedAmount.ShouldBe(5m, "the later revision's total stands, and 100 of it is kept already");
        first.CapturedAmount.ShouldBe(100m);
        _provider.Refunds.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_supplement_applied_before_the_despatch_waits_for_it()
    {
        PaymentIntent first = Authorised(0, 40m);
        PaymentIntent second = Authorised(1, 5m, applied: false);

        await AmendAsync(1, 45m, supplement: 1);

        _provider.Captures.ShouldBeEmpty();

        await DespatchAsync();

        first.CapturedAmount.ShouldBe(40m);
        second.CapturedAmount.ShouldBe(5m);
    }

    [Fact]
    public async Task A_supplement_applied_after_an_early_capture_waits_for_the_despatch()
    {
        PaymentIntent first = Authorised(0, 45m);
        PaymentIntent second = Authorised(1, 5m, applied: false);
        await CaptureAsync(new CapturePaymentCommand(_order.Value, 40m, "EUR"));

        await AmendAsync(1, 45m, supplement: 1);

        first.CapturedAmount.ShouldBe(40m);
        second.Status.ShouldBe(PaymentIntentStatus.Authorised, "the goods have not left (ADR-373)");

        await DespatchAsync();

        second.CapturedAmount.ShouldBe(5m);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_despatch_after_an_early_capture_takes_no_more_than_the_order_still_owes(bool leftBefore)
    {
        // The later amendment is handled first and refunds the early capture down to its total.
        PaymentIntent first = Captured(0, 45m);
        PaymentIntent second = Authorised(1, 5m, applied: false);
        await AmendAsync(2, 40m);
        await AmendAsync(1, 50m, supplement: 1);

        // The goods may leave before the early capture and Payments hear of it only after.
        if (leftBefore)
            _orders.Record = _orders.Record! with { DispatchedAt = first.CapturedAt!.Value.AddMinutes(-10) };

        await DespatchAsync();

        _provider.Refunds.ShouldHaveSingleItem().Amount.ShouldBe(5m);
        first.CapturedAmount.ShouldBe(45m);
        second.CapturedAmount.ShouldBe(0m, "the 40 of the later total is kept already");
    }

    [Fact]
    public async Task A_supplement_its_provider_captured_unasked_takes_nothing_off_the_first_payment()
    {
        // Its proposal is still open, and its end returns the money (ADR-372).
        PaymentIntent first = Authorised(0, 45m);
        PaymentIntent second = Authorised(1, 5m, applied: false);
        second.Capture(5m, Now.AddMinutes(-10)).ShouldBeTrue();

        await DespatchAsync();

        first.CapturedAmount.ShouldBe(40m, "the whole of what was ordered");
    }

    [Fact]
    public async Task A_supplement_applied_after_the_despatch_of_an_order_paid_on_delivery_is_taken()
    {
        PaymentIntent first = PaymentIntent.Open(Payment(0), 40m, "EUR", "default", Now.AddMinutes(-30));
        first.ConfirmOnDelivery($"{_order.Value}", Now.AddMinutes(-30)).ShouldBeTrue();
        first.ClearDomainEvents();
        _intents.Seed(first);
        PaymentIntent second = Authorised(1, 5m, applied: false);
        await DespatchAsync();

        await AmendAsync(1, 45m, supplement: 1);

        first.Status.ShouldBe(PaymentIntentStatus.OnDelivery, "its money is the carrier's to collect (ADR-271)");
        second.CapturedAmount.ShouldBe(5m);
    }

    [Fact]
    public async Task A_supplement_that_brings_the_first_payment_back_under_its_hold_has_both_taken()
    {
        // A later amendment handled first puts the total above the first hold, so the despatch takes nothing.
        PaymentIntent first = Authorised(0, 100m);
        PaymentIntent second = Authorised(1, 20m, applied: false);
        await AmendAsync(2, 120m);
        (await DespatchAsync()).Error.ShouldBe(CaptureErrors.AboveAuthorised);

        await AmendAsync(1, 120m, supplement: 1);

        first.CapturedAmount.ShouldBe(100m);
        second.CapturedAmount.ShouldBe(20m);
    }

    [Fact]
    public async Task An_amendment_already_passed_still_applies_its_supplement()
    {
        PaymentIntent second = Authorised(1, 5m, applied: false);
        Authorised(0, 45m);
        await AmendAsync(2, 44m);

        await AmendAsync(1, 45m, supplement: 1);
        await DespatchAsync();

        second.CapturedAmount.ShouldBe(5m);
        _orders.Record!.TotalAmount.ShouldBe(44m, "the later revision's total stands");
    }

    [Fact]
    public async Task A_first_payment_a_rule_refuses_leaves_the_supplements_to_be_taken()
    {
        PaymentIntent first = Authorised(0, 45m);
        PaymentIntent second = Authorised(1, 5m);
        Total(60m);

        Result despatched = await DespatchAsync();

        despatched.Error.ShouldBe(CaptureErrors.AboveAuthorised, "the first is due 55, above the 45 it holds");
        first.Status.ShouldBe(PaymentIntentStatus.Authorised);
        second.CapturedAmount.ShouldBe(5m);
    }

    [Fact]
    public async Task A_despatch_delivered_again_takes_only_what_a_fault_left()
    {
        Captured(0, 40m);
        PaymentIntent second = Authorised(1, 5m);
        Total(45m);

        await DespatchAsync();

        _provider.Captures.ShouldHaveSingleItem().Payment.ShouldBe(Payment(1).Key);
        second.Status.ShouldBe(PaymentIntentStatus.Captured);
    }

    [Fact]
    public async Task A_despatch_takes_from_the_first_payment_what_an_amendment_returned_of_a_supplement()
    {
        PaymentIntent first = Authorised(0, 40m);
        PaymentIntent second = Captured(1, 20m);
        await AmendAsync(1, 10m);
        await AmendAsync(2, 50m);

        await DespatchAsync();

        RefundRequest refund = _provider.Refunds.ShouldHaveSingleItem();
        refund.Reference.ShouldBe(second.Reference);
        refund.Amount.ShouldBe(10m);
        first.CapturedAmount.ShouldBe(40m, "the supplement keeps 10 of the 50");
    }

    [Fact]
    public async Task An_amount_a_caller_names_is_taken_from_the_first_payment_alone()
    {
        PaymentIntent first = Authorised(0, 45m);
        PaymentIntent second = Authorised(1, 5m);

        await CaptureAsync(new CapturePaymentCommand(_order.Value, 30m, "EUR"));

        first.CapturedAmount.ShouldBe(30m);
        second.Status.ShouldBe(PaymentIntentStatus.Authorised);
    }

    [Fact]
    public async Task A_lower_total_after_the_captures_is_refunded_from_the_newest_payment_back()
    {
        PaymentIntent first = Captured(0, 40m);
        PaymentIntent second = Captured(1, 5m);
        PaymentIntent third = Captured(2, 7m);

        await AmendAsync(1, 38m);

        _provider.Refunds.ShouldBe(
        [
            Returned(third, 7m),
            Returned(second, 5m),
            Returned(first, 2m)
        ]);
        _refunds.Added.Select(r => r.Sequence).ShouldBe([2, 1, 0]);

        RefundRequest Returned(PaymentIntent payment, decimal amount) =>
            new(
                RefundRequest.AmendmentRefundId(payment.RefundIdKey, 1),
                payment.Reference!,
                amount,
                "EUR",
                DeclineReasons.OrderAmended);
    }

    [Fact]
    public async Task An_amendment_delivered_again_finishes_the_refunds_a_fault_left_and_repeats_none()
    {
        Captured(0, 40m);
        Captured(1, 5m);
        RecordOrderAmendedCommand command = new(_order.Value, 1, 38m, "EUR");
        (await Amender().HandleAsync(command, Ct)).Value.ShouldBe(new AmendedReturn(0, 2m));

        await AmendAsync(1, 38m);
        await AmendAsync(1, 38m);

        _provider.Refunds.Select(r => r.Amount).ShouldBe([5m, 2m]);
    }

    [Fact]
    public async Task A_refund_a_provider_refuses_as_another_faults_the_delivery_once_the_others_are_asked_for()
    {
        Captured(0, 40m);
        Captured(1, 5m);
        _provider.MismatchedReference = "psp_1";

        await Should.ThrowAsync<PaymentMismatchException>(() => AmendAsync(1, 38m));

        _provider.Refunds.ShouldHaveSingleItem().Amount.ShouldBe(2m, "the first payment's own part");
        _refunds.Added.Select(r => (r.Amount, r.Status, r.AwaitsAnswer)).ShouldBe(
        [
            (5m, RefundStatus.Accepted, true),
            (2m, RefundStatus.Succeeded, false)
        ]);
    }

    [Fact]
    public async Task A_refund_whose_answer_was_lost_is_finished_by_the_orders_cancellation_beside_the_rest()
    {
        Captured(0, 40m);
        await LoseTheAnswerAsync(() => AmendAsync(1, 38m));

        await CancelAsync();

        _provider.Refunds.Select(r => r.Amount).ShouldBe([2m, 38m], ignoreOrder: true);
    }

    [Fact]
    public async Task A_refund_whose_answer_was_lost_is_finished_by_a_despatch_that_a_rule_refuses()
    {
        Authorised(0, 45m).RecordCaptureFailure("capture_expired", Now).ShouldBeTrue();
        Captured(1, 5m);
        await LoseTheAnswerAsync(() => AmendAsync(1, 3m));

        await DespatchAsync();

        _provider.Refunds.ShouldHaveSingleItem().Amount.ShouldBe(2m);
    }

    [Fact]
    public async Task A_cancellations_refund_whose_answer_was_lost_is_asked_for_unchanged_after_another_refund()
    {
        Captured(0, 40m);
        await LoseTheAnswerAsync(CancelAsync);
        SeedOperatorRefund(0, 15m);

        await CancelAsync();

        RefundRequest asked = _provider.Refunds.ShouldHaveSingleItem();
        asked.RefundId.ShouldBe(RefundRequest.CancellationRefundId(_order.Value));
        asked.Amount.ShouldBe(40m, "the provider refuses another amount under the same id");
        _refunds.Added.ShouldHaveSingleItem().Status.ShouldBe(RefundStatus.Succeeded);
    }

    [Fact]
    public async Task A_closed_supplements_refund_whose_answer_was_lost_is_asked_for_unchanged_after_another_refund()
    {
        Captured(0, 40m);
        Captured(1, 5m);
        await LoseTheAnswerAsync(() => CloseAsync(1));
        SeedOperatorRefund(1, 2m);

        await CloseAsync(1);

        RefundRequest asked = _provider.Refunds.ShouldHaveSingleItem();
        asked.Reference.ShouldBe("psp_1");
        asked.Amount.ShouldBe(5m, "the provider refuses another amount under the same id");
        _refunds.Added.ShouldHaveSingleItem().Status.ShouldBe(RefundStatus.Succeeded);
    }

    private void SeedOperatorRefund(int sequence, decimal amount) =>
        _refunds.Seed(Refund.Requested(
            RefundId.New(),
            Payment(sequence),
            $"psp_{sequence}",
            amount,
            "EUR",
            "goodwill",
            Now));

    private async Task LoseTheAnswerAsync(Func<Task> trigger)
    {
        _provider.RefundFault = new PaymentProviderUnavailableException("The answer was lost.");
        await Should.ThrowAsync<PaymentProviderUnavailableException>(trigger);
        _provider.RefundFault = null;
    }

    [Fact]
    public async Task A_part_a_provider_refused_is_not_taken_from_another_payment_instead()
    {
        Captured(0, 40m);
        Captured(1, 5m);
        _provider.RefundAnswer = new RefundResult.Declined("refused");

        await AmendAsync(1, 38m);
        await AmendAsync(1, 38m);

        _provider.Refunds.Select(r => r.Amount).ShouldBe([5m, 2m]);
    }

    [Fact]
    public async Task A_total_amended_between_two_captures_counts_the_supplement_still_to_take()
    {
        PaymentIntent first = Captured(0, 40m);
        Authorised(1, 5m);

        await AmendAsync(1, 43m);

        RefundRequest refund = _provider.Refunds.ShouldHaveSingleItem();
        refund.Reference.ShouldBe(first.Reference);
        refund.Amount.ShouldBe(2m, "the supplement is still taken whole");
    }

    [Fact]
    public async Task A_cancellation_ends_every_payment_of_the_order()
    {
        Captured(0, 40m);
        Authorised(1, 5m);
        PaymentIntent waiting = PaymentIntent.Open(Payment(2), 7m, "EUR", "default", Now);
        _intents.Seed(waiting);

        await CancelAsync();

        _provider.Refunds.ShouldHaveSingleItem().Reference.ShouldBe("psp_0");
        _provider.Voids.ShouldHaveSingleItem().Payment.ShouldBe(Payment(1).Key);
        waiting.Status.ShouldBe(PaymentIntentStatus.Cancelled);
        waiting.DeclineReason.ShouldBe(DeclineReasons.OrderCancelled);
    }

    [Fact]
    public async Task A_supplement_that_cannot_be_voided_keeps_no_refund_of_the_first_payment_waiting()
    {
        Captured(0, 40m);
        Authorised(1, 5m);
        _provider.VoidFault = new PaymentMismatchException("The hold is another payment's.");

        await Should.ThrowAsync<PaymentMismatchException>(CancelAsync);

        _provider.Refunds.ShouldHaveSingleItem().Amount.ShouldBe(40m);
    }

    [Fact]
    public async Task A_supplements_fault_a_retry_mends_is_thrown_over_a_refund_no_retry_does()
    {
        Captured(0, 40m);
        Authorised(1, 5m);
        _provider.VoidFault = new PaymentProviderUnavailableException("No answer.");
        _provider.MismatchedReference = "psp_0";

        await Should.ThrowAsync<PaymentProviderUnavailableException>(CancelAsync);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_refunds_fault_a_retry_mends_is_thrown_over_a_supplement_no_retry_does(bool mismatched)
    {
        Captured(0, 40m);
        Authorised(1, 5m);
        _provider.VoidFault = mismatched
            ? new PaymentMismatchException("The hold is another payment's.")
            : new UnknownPaymentChannelException("gone");
        _provider.RefundFault = new PaymentProviderUnavailableException("No answer.");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(CancelAsync);
    }

    private async Task CancelAsync()
    {
        LoopingDispatcher dispatcher =
            new(command => command is AskSavedRefundCommand ask
                ? Asker().HandleAsync(ask, Ct)
                : Canceller().HandleAsync((RecordOrderCancelledCommand)command, Ct));

        await new OrderCancelledHandler(dispatcher).HandleAsync(
            new OrderCancelled
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = _order.Value,
                OccurredAt = Now,
                OrderId = _order.Value,
                CustomerId = Guid.CreateVersion7(),
                Reason = CancelReasons.CustomerRequest
            },
            Ct);
    }

    [Fact]
    public async Task An_acceptance_or_a_close_that_names_no_supplement_asks_for_nothing()
    {
        LoopingDispatcher dispatcher = new(_ => throw new InvalidOperationException("Nothing is sent."));

        await new OrderAmendmentAcceptedHandler(dispatcher).HandleAsync(
            new OrderAmendmentAccepted
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = _order.Value,
                OccurredAt = Now,
                OrderId = _order.Value,
                ProposalId = Guid.CreateVersion7(),
                TotalAmount = 40m,
                Currency = "EUR"
            },
            Ct);
        await new OrderAmendmentClosedHandler(dispatcher).HandleAsync(
            new OrderAmendmentClosed
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = _order.Value,
                OccurredAt = Now,
                OrderId = _order.Value,
                ProposalId = Guid.CreateVersion7(),
                Outcome = "declined"
            },
            Ct);
    }

    [Fact]
    public void No_id_a_supplements_refund_takes_can_be_worked_out_from_its_order()
    {
        PaymentIntent one = Authorised(1, 5m);
        Guid[] ids = [.. IdsOf(one)];

        ids.Distinct().Count().ShouldBe(ids.Length);
        IdsOf(Authorised(1, 5m)).ShouldNotContain(id => ids.Contains(id), "another key gives other ids (ADR-325)");
        IdsOf(one).ShouldBe(ids, "a retried unit replays the refund");
        ids.SelectMany(RefundRequest.OrdersReserving).ShouldNotContain(_order.Value);

        static IEnumerable<Guid> IdsOf(PaymentIntent payment) =>
        [
            RefundIds.OneStep(payment.Id, payment.RefundIdKey),
            RefundIds.Late(payment.Id, payment.RefundIdKey),
            RefundIds.Cancellation(payment.Id, payment.RefundIdKey),
            RefundRequest.AmendmentRefundId(payment.RefundIdKey, 1)
        ];
    }

    private async Task<Result> DespatchAsync()
    {
        await new RecordOrderDispatchedHandler(_orders).HandleAsync(
            new RecordOrderDispatchedCommand(_order.Value, Now),
            Ct);
        return await CaptureAsync(new CapturePaymentCommand(_order.Value, null, null));
    }

    private Task<Result> CaptureAsync(CapturePaymentCommand capture)
    {
        LoopingDispatcher dispatcher = new(command => command is AskSavedRefundCommand ask
            ? Asker().HandleAsync(ask, Ct)
            : new TakeCaptureHandler(
                    _orders,
                    _intents,
                    _refunds,
                    Channels,
                    new FixedClock(Now),
                    NullLogger<TakeCaptureHandler>.Instance)
                .HandleAsync((TakeCaptureCommand)command, Ct));

        return new CapturePaymentHandler(
                dispatcher,
                new CaptureMetrics(
                    _services.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>()))
            .HandleAsync(capture, Ct);
    }

    private Task AmendAsync(int revision, decimal total, int? supplement = null) =>
        new OrderAmendedHandler(
                new LoopingDispatcher(command => command switch
                {
                    CapturePaymentCommand capture => CaptureAsync(capture),
                    AskSavedRefundCommand ask => Asker().HandleAsync(ask, Ct),
                    _ => Amender().HandleAsync((RecordOrderAmendedCommand)command, Ct)
                }))
            .HandleAsync(
                new OrderAmended
                {
                    MessageId = Guid.CreateVersion7(),
                    CorrelationId = _order.Value,
                    OccurredAt = Now,
                    OrderId = _order.Value,
                    Revision = revision,
                    TotalAmount = total,
                    Currency = "EUR",
                    SupplementSequence = supplement,
                    Lines = []
                },
                Ct);

    [Fact]
    public void The_first_attempt_keeps_its_orders_refund_ids_and_each_later_one_has_its_own()
    {
        Guid key = Guid.NewGuid();
        Guid otherKey = Guid.NewGuid();
        PaymentIntentId first = PaymentIntentId.First(_order);
        PaymentIntentId second = PaymentIntentId.First(_order, 2);
        PaymentIntentId third = PaymentIntentId.First(_order, 3);

        RefundIds.OneStep(first, key).ShouldBe(RefundRequest.OneStepRefundId(_order.Value));
        RefundIds.Late(first, key).ShouldBe(RefundRequest.LateRefundId(_order.Value));
        RefundIds.Cancellation(first, key).ShouldBe(RefundRequest.CancellationRefundId(_order.Value));
        RefundIds.OneStep(second, key).ShouldNotBe(RefundIds.OneStep(third, otherKey));
        RefundIds.Late(second, key).ShouldNotBe(RefundIds.Late(third, otherKey));
        RefundIds.Cancellation(second, key).ShouldNotBe(RefundIds.Cancellation(third, otherKey));
        RefundIds.OneStep(second, key).ShouldNotBe(RefundRequest.OneStepRefundId(_order.Value));
        RefundIds.Late(second, key).ShouldNotBe(RefundRequest.LateRefundId(_order.Value));
        RefundIds.Cancellation(second, key).ShouldNotBe(RefundRequest.CancellationRefundId(_order.Value));
    }

    private RecordOrderAmendedHandler Amender() =>
        new(
            _orders,
            _intents,
            _refunds,
            Channels,
            new FixedClock(Now),
            NullLogger<RecordOrderAmendedHandler>.Instance);

    private AskSavedRefundHandler Asker() =>
        new(
            _orders,
            _intents,
            _refunds,
            Channels,
            new FixedClock(Now),
            NullLogger<AskSavedRefundHandler>.Instance);

    private RecordOrderCancelledHandler Canceller() => new(_orders, _intents, _refunds, Channels, new FixedClock(Now));

    /// <summary>Runs each unit a bus handler sends, in the order it sends them.</summary>
    private sealed class LoopingDispatcher(Func<object, Task> run) : IDispatcher
    {
        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct) =>
            (Task<TResult>)run(command);

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
