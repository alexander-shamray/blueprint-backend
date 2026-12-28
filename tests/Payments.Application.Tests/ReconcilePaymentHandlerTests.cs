using Common.Application;
using Payments.Application.Intents.StartPayment;
using Payments.Application.Provider;
using Payments.Application.Reconciliation;
using Payments.Application.Reconciliation.ApplyProviderStatus;
using Payments.Application.Reconciliation.EndUnansweredChecks;
using Payments.Application.Reconciliation.ReconcilePayment;
using Payments.Application.Reconciliation.RecordLateReturn;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-252: the provider is asked with no unit of work open, and its answer applied in one.</summary>
public class ReconcilePaymentHandlerTests
{
    private static readonly Guid Order = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly Guid RefundIdKey = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private readonly List<string> _steps = [];
    private readonly Dispatcher _dispatcher;
    private readonly RecordingProvider _provider = new();
    private readonly OneChannel _channels;

    public ReconcilePaymentHandlerTests()
    {
        _dispatcher = new Dispatcher(_steps);
        _channels = new OneChannel(_provider);
    }

    private async Task<string> Reconcile(string? reference, bool closing = false, string? endedReason = null)
    {
        Result<string> result = await new ReconcilePaymentHandler(_dispatcher, _channels).HandleAsync(
            new ReconcilePaymentCommand(
                PaymentIntentId.First(new OrderId(Order)),
                "second",
                reference,
                42.10m,
                "EUR",
                closing,
                RefundIdKey,
                endedReason),
            TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        return result.Value;
    }

    [Fact]
    public async Task The_provider_is_asked_on_the_intents_channel_and_its_answer_applied()
    {
        ProviderPayment answer = new("psp_1", ProviderPayment.Authorised, 42.10m, 0m, "EUR", []);
        _provider.Payment = answer;
        _dispatcher.Applied = ReconciliationOutcomes.Settled;

        (await Reconcile("psp_1", closing: true)).ShouldBe(ReconciliationOutcomes.Settled);

        _provider.Gets.ShouldBe(["psp_1"]);
        _channels.Asked.ShouldBe(["second"], "the channel the payment was opened on, not the default of the moment");
        _dispatcher.Sent
            .ShouldHaveSingleItem()
            .ShouldBe(new ApplyProviderStatusCommand(PaymentIntentId.First(new OrderId(Order)), "psp_1", answer, true));
    }

    [Fact]
    public async Task A_payment_the_provider_does_not_know_is_still_applied_so_it_can_be_closed()
    {
        _provider.Payment = null;
        _dispatcher.Applied = ReconciliationOutcomes.Unknown;

        (await Reconcile("psp_1")).ShouldBe(ReconciliationOutcomes.Unknown);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(new ApplyProviderStatusCommand(
            PaymentIntentId.First(new OrderId(Order)),
            "psp_1",
            null,
            false));
    }

    [Fact]
    public async Task A_payment_with_no_reference_has_start_issued_again()
    {
        (await Reconcile(null)).ShouldBe(ReconciliationOutcomes.Restarted);

        _provider.Gets.ShouldBeEmpty();
        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(new StartPaymentCommand(
            PaymentIntentId.First(new OrderId(Order)),
            42.10m,
            "EUR"));
    }

    [Fact]
    public async Task A_payment_that_took_its_answer_since_the_claim_is_stale_and_not_restarted()
    {
        _dispatcher.Started = Result.Success(new StartedPayment(StartOutcomes.Acknowledged));

        (await Reconcile(null)).ShouldBe(ReconciliationOutcomes.Stale);
    }

    [Fact]
    public async Task A_cancelled_payment_nothing_is_held_for_is_unheld_and_checked_again()
    {
        // ADR-253: the first Start may still be in flight at the provider, so this check is not the last.
        _dispatcher.Started = Result.Success(new StartedPayment(StartOutcomes.NothingHeld));

        (await Reconcile(null)).ShouldBe(ReconciliationOutcomes.Unheld);

        _dispatcher.Sent.OfType<EndUnansweredChecksCommand>().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_cancelled_payments_last_check_that_finds_nothing_ends_its_checks()
    {
        _dispatcher.Started = Result.Success(new StartedPayment(StartOutcomes.NothingHeld));
        _dispatcher.Ended = ReconciliationOutcomes.Closed;

        (await Reconcile(null, closing: true)).ShouldBe(ReconciliationOutcomes.Closed);

        _steps.ShouldBe([nameof(StartPaymentCommand), nameof(EndUnansweredChecksCommand)]);
        _dispatcher.Sent.OfType<EndUnansweredChecksCommand>()
            .ShouldHaveSingleItem()
            .ShouldBe(new EndUnansweredChecksCommand(PaymentIntentId.First(new OrderId(Order))));
    }

    [Fact]
    public async Task A_cancelled_payments_last_check_that_started_it_again_ends_its_checks_where_no_reference_came()
    {
        // A channel that cannot be asked, and a Start it declined: nothing more will be learnt by asking again.
        _dispatcher.Ended = ReconciliationOutcomes.Closed;

        (await Reconcile(null, closing: true)).ShouldBe(ReconciliationOutcomes.Closed);
    }

    [Theory]
    [InlineData(StartOutcomes.Started, ReconciliationOutcomes.Restarted)]
    [InlineData(StartOutcomes.Acknowledged, ReconciliationOutcomes.Stale)]
    [InlineData(StartOutcomes.NothingHeld, ReconciliationOutcomes.Unheld)]
    public async Task A_last_check_the_intent_moved_on_from_keeps_its_own_outcome(string started, string outcome)
    {
        // The Start recorded a reference, or the intent settled meanwhile: its checks are not this one's to end.
        _dispatcher.Started = Result.Success(new StartedPayment(started));
        _dispatcher.Ended = ReconciliationOutcomes.Stale;

        (await Reconcile(null, closing: true)).ShouldBe(outcome);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, DeclineReasons.Repriced)]
    public async Task A_payment_start_found_taken_is_refunded_from_that_read_and_not_read_again(
        bool closing,
        string? ended)
    {
        _dispatcher.Started = Result.Success(
            new StartedPayment(StartOutcomes.TakenAfterEnd, Held(ProviderPayment.Captured)));

        (await Reconcile(null, closing, ended)).ShouldBe(ReconciliationOutcomes.Returned);

        _provider.Gets.ShouldBeEmpty();
        _provider.Voids.ShouldBeEmpty();
        _channels.Asked.ShouldBe(["second"]);
        _provider.Refunds.ShouldHaveSingleItem().ShouldBe(
            new RefundRequest(
                RefundRequest.LateRefundId(Order),
                "psp_1",
                42.10m,
                "EUR",
                ended ?? DeclineReasons.OrderCancelled));
        _steps.ShouldBe([nameof(StartPaymentCommand), nameof(RecordLateReturnCommand)]);
    }

    [Fact]
    public async Task A_start_that_fails_again_is_the_callers_fault_to_back_off_on()
    {
        _dispatcher.Started = Result.Failure<StartedPayment>(Error.Rule("payment.order_not_placed", "not placed"));

        Result<string> result = await new ReconcilePaymentHandler(_dispatcher, _channels).HandleAsync(
            new ReconcilePaymentCommand(
                PaymentIntentId.First(new OrderId(Order)),
                "second",
                null,
                42.10m,
                "EUR",
                false,
                RefundIdKey,
                null),
            TestContext.Current.CancellationToken);

        result.IsFailure.ShouldBeTrue();
        _dispatcher.Sent.OfType<EndUnansweredChecksCommand>().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_provider_that_cannot_answer_applies_nothing()
    {
        _provider.GetFault = new PaymentProviderUnavailableException("down");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => Reconcile("psp_1"));

        _dispatcher.Sent.ShouldBeEmpty();
    }

    private static ProviderPayment Held(string status, params ProviderRefund[] refunds) =>
        new("psp_1", status, 42.10m, status == ProviderPayment.Captured ? 42.10m : 0m, "EUR", refunds);

    [Theory]
    [InlineData(ReconciliationOutcomes.Late)]
    [InlineData(ReconciliationOutcomes.ReturnOwed)]
    public async Task A_late_authorisation_is_voided_under_a_key_of_its_own_and_recorded_returned(string applied)
    {
        _provider.Payment = Held(ProviderPayment.Authorised);
        _dispatcher.Applied = applied;

        (await Reconcile("psp_1")).ShouldBe(ReconciliationOutcomes.Returned);

        _provider.Voids.ShouldHaveSingleItem().ShouldBe(new VoidRequest(
            PaymentIntentId.First(new OrderId(Order)).Key,
            "psp_1",
            AfterCancellation: true));
        _provider.Refunds.ShouldBeEmpty();
        _steps.ShouldBe([nameof(ApplyProviderStatusCommand), nameof(RecordLateReturnCommand)]);
        _dispatcher.Sent[^1].ShouldBe(new RecordLateReturnCommand(
            PaymentIntentId.First(new OrderId(Order)),
            "psp_1",
            null));
    }

    [Fact]
    public async Task A_late_capture_is_refunded_whole_under_an_id_of_its_own()
    {
        _provider.Payment = Held(ProviderPayment.Captured);
        _dispatcher.Applied = ReconciliationOutcomes.Late;

        (await Reconcile("psp_1", closing: true)).ShouldBe(ReconciliationOutcomes.Returned);

        _provider.Voids.ShouldBeEmpty();
        _provider.Refunds.ShouldHaveSingleItem().ShouldBe(
            new RefundRequest(
                RefundRequest.LateRefundId(Order),
                "psp_1",
                42.10m,
                "EUR",
                DeclineReasons.OrderCancelled));

        // ADR-258: the refund it made is handed to the unit that records it as a row.
        _dispatcher.Sent[^1].ShouldBe(
            new RecordLateReturnCommand(
                PaymentIntentId.First(new OrderId(Order)),
                "psp_1",
                null,
                new LateRefund(42.10m, "EUR", ProviderRefund.Succeeded)));
    }

    [Theory]
    [InlineData(DeclineReasons.Repriced, DeclineReasons.Repriced)]
    [InlineData(DeclineReasons.OrderCancelled, DeclineReasons.OrderCancelled)]
    [InlineData(null, DeclineReasons.OrderCancelled)]
    public async Task A_late_refund_says_why_its_payment_was_ended(string? ended, string reason)
    {
        _provider.Payment = Held(ProviderPayment.Captured);
        _dispatcher.Applied = ReconciliationOutcomes.Late;

        await Reconcile("psp_1", endedReason: ended);

        _provider.Refunds.ShouldHaveSingleItem().Reason.ShouldBe(reason);
    }

    [Fact]
    public async Task A_refund_the_provider_took_and_has_not_settled_is_asked_about_again()
    {
        _provider.Payment = Held(ProviderPayment.Captured);
        _provider.RefundAnswer = new RefundResult.Accepted();
        _dispatcher.Applied = ReconciliationOutcomes.ReturnOwed;

        (await Reconcile("psp_1")).ShouldBe(ReconciliationOutcomes.Returning);

        // ADR-258: recorded as a row that waits, and the checks go on.
        _dispatcher.Sent[^1].ShouldBe(
            new RecordLateReturnCommand(
                PaymentIntentId.First(new OrderId(Order)),
                "psp_1",
                null,
                new LateRefund(42.10m, "EUR", ProviderRefund.Accepted),
                InFlight: true));
    }

    [Fact]
    public async Task Another_refund_in_flight_that_covers_the_money_is_waited_for_and_is_no_row_of_this_services()
    {
        _provider.Payment = Held(
            ProviderPayment.Captured,
            new ProviderRefund(Guid.NewGuid(), ProviderRefund.Accepted, 42.10m));
        _dispatcher.Applied = ReconciliationOutcomes.ReturnOwed;

        (await Reconcile("psp_1")).ShouldBe(ReconciliationOutcomes.Returning);

        _provider.Refunds.ShouldBeEmpty();
        _dispatcher.Sent.OfType<RecordLateReturnCommand>().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_refund_the_provider_refuses_is_recorded_for_a_person()
    {
        _provider.Payment = Held(ProviderPayment.Captured);
        _provider.RefundAnswer = new RefundResult.Declined("refund_window_closed");
        _dispatcher.Applied = ReconciliationOutcomes.Late;

        (await Reconcile("psp_1")).ShouldBe(ReconciliationOutcomes.Unreturned);

        _dispatcher.Sent[^1].ShouldBe(
            new RecordLateReturnCommand(
                PaymentIntentId.First(new OrderId(Order)),
                "psp_1",
                "refund_window_closed",
                new LateRefund(42.10m, "EUR", ProviderRefund.Failed)));
    }

    [Fact]
    public async Task Money_a_person_already_returned_is_recorded_and_not_refunded_twice()
    {
        _provider.Payment = Held(
            ProviderPayment.Captured,
            new ProviderRefund(Guid.NewGuid(), ProviderRefund.Succeeded, 42.10m));
        _dispatcher.Applied = ReconciliationOutcomes.ReturnOwed;

        (await Reconcile("psp_1")).ShouldBe(ReconciliationOutcomes.Returned);

        _provider.Refunds.ShouldBeEmpty();
    }

    [Fact]
    public async Task Only_what_is_not_yet_back_is_refunded()
    {
        _provider.Payment = Held(
            ProviderPayment.Captured,
            new ProviderRefund(Guid.NewGuid(), ProviderRefund.Succeeded, 10m),
            new ProviderRefund(Guid.NewGuid(), ProviderRefund.Failed, 30m));
        _dispatcher.Applied = ReconciliationOutcomes.ReturnOwed;

        (await Reconcile("psp_1")).ShouldBe(ReconciliationOutcomes.Returned);

        _provider.Refunds.ShouldHaveSingleItem().Amount.ShouldBe(32.10m);
    }

    [Fact]
    public async Task A_refund_still_in_flight_at_the_provider_is_waited_for_without_another()
    {
        _provider.Payment = Held(
            ProviderPayment.Captured,
            new ProviderRefund(RefundRequest.LateRefundId(Order), ProviderRefund.Accepted, 42.10m));
        _dispatcher.Applied = ReconciliationOutcomes.ReturnOwed;

        (await Reconcile("psp_1")).ShouldBe(ReconciliationOutcomes.Returning);

        _provider.Refunds.ShouldBeEmpty();
        _dispatcher.Sent[^1].ShouldBe(
            new RecordLateReturnCommand(
                PaymentIntentId.First(new OrderId(Order)),
                "psp_1",
                null,
                new LateRefund(42.10m, "EUR", ProviderRefund.Accepted),
                InFlight: true));
    }

    [Fact]
    public async Task A_late_refund_the_provider_took_and_then_failed_is_for_a_person_and_not_sent_again()
    {
        // Under the refund's id the provider would replay "accepted" for ever.
        _provider.Payment = Held(
            ProviderPayment.Captured,
            new ProviderRefund(RefundRequest.LateRefundId(Order), ProviderRefund.Failed, 42.10m));
        _dispatcher.Applied = ReconciliationOutcomes.ReturnOwed;

        (await Reconcile("psp_1")).ShouldBe(ReconciliationOutcomes.Unreturned);

        _provider.Refunds.ShouldBeEmpty();
        _dispatcher.Sent[^1].ShouldBe(
            new RecordLateReturnCommand(
                PaymentIntentId.First(new OrderId(Order)),
                "psp_1",
                ReconcilePaymentHandler.RefundFailed,
                new LateRefund(42.10m, "EUR", ProviderRefund.Failed)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public async Task A_late_refund_the_provider_refused_is_never_sent_again_while_the_money_is_held(int byHand)
    {
        // ADR-261: a refusal is no refund the read shows, so the row recorded by the check before says it.
        _provider.Payment = byHand == 0
            ? Held(ProviderPayment.Captured)
            : Held(ProviderPayment.Captured, new ProviderRefund(Guid.NewGuid(), ProviderRefund.Succeeded, byHand));
        _dispatcher.Applied = ReconciliationOutcomes.ReturnRefused;

        (await Reconcile("psp_1")).ShouldBe(ReconciliationOutcomes.Unreturned);

        _provider.Refunds.ShouldBeEmpty();
        _dispatcher.Sent[^1].ShouldBe(
            new RecordLateReturnCommand(
                PaymentIntentId.First(new OrderId(Order)),
                "psp_1",
                ReconcilePaymentHandler.RefundRefused));
    }

    [Theory]
    [InlineData(ProviderRefund.Accepted, true, ReconciliationOutcomes.Returning)]
    [InlineData(ProviderRefund.Succeeded, true, ReconciliationOutcomes.Returned)]
    [InlineData(ProviderRefund.Accepted, false, ReconciliationOutcomes.Returning)]
    [InlineData(ProviderRefund.Succeeded, false, ReconciliationOutcomes.Returned)]
    public async Task Money_a_person_returned_after_this_services_refund_failed_is_back(
        string byHand,
        bool shown,
        string outcome)
    {
        // Shown: the provider took the refund and failed it. Not shown: it refused the refund when asked.
        ProviderRefund theirs = new(Guid.NewGuid(), byHand, 42.10m);
        ProviderRefund own = new(RefundRequest.LateRefundId(Order), ProviderRefund.Failed, 42.10m);
        _provider.Payment = shown
            ? Held(ProviderPayment.Captured, own, theirs)
            : Held(ProviderPayment.Captured, theirs);
        _dispatcher.Applied = ReconciliationOutcomes.ReturnRefused;

        (await Reconcile("psp_1")).ShouldBe(outcome);

        _provider.Refunds.ShouldBeEmpty();
        _dispatcher.Sent.OfType<RecordLateReturnCommand>().ShouldAllBe(c => c.Refusal == null);
    }

    [Theory]
    [InlineData(ProviderRefund.Accepted, ReconciliationOutcomes.Returning)]
    [InlineData(ProviderRefund.Succeeded, ReconciliationOutcomes.Unreturned)]
    public async Task A_late_refund_that_stands_and_no_longer_covers_the_capture_is_never_sent_again(
        string own,
        string outcome)
    {
        // A person's refund failed after this one was sized without it: the id would replay the first answer.
        _provider.Payment = Held(
            ProviderPayment.Captured,
            new ProviderRefund(RefundRequest.LateRefundId(Order), own, 32.10m),
            new ProviderRefund(Guid.NewGuid(), ProviderRefund.Failed, 10m));
        _dispatcher.Applied = ReconciliationOutcomes.ReturnOwed;

        (await Reconcile("psp_1")).ShouldBe(outcome);

        _provider.Refunds.ShouldBeEmpty();

        // The row is settled as the provider has it whichever way the return went.
        LateRefund late = new(32.10m, "EUR", own);
        _dispatcher.Sent[^1].ShouldBe(
            outcome == ReconciliationOutcomes.Unreturned
                ? new RecordLateReturnCommand(
                    PaymentIntentId.First(new OrderId(Order)),
                    "psp_1",
                    ReconcilePaymentHandler.RefundShort,
                    late)
                : new RecordLateReturnCommand(
                    PaymentIntentId.First(new OrderId(Order)),
                    "psp_1",
                    null,
                    late,
                    InFlight: true));
    }

    [Fact]
    public async Task A_void_that_faults_records_nothing_so_the_next_check_finds_the_money_again()
    {
        _provider.Payment = Held(ProviderPayment.Authorised);
        _provider.VoidFault = new PaymentProviderUnavailableException("down");
        _dispatcher.Applied = ReconciliationOutcomes.Late;

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => Reconcile("psp_1"));

        _dispatcher.Sent.OfType<RecordLateReturnCommand>().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_payment_that_is_not_late_is_returned_nothing()
    {
        _provider.Payment = Held(ProviderPayment.Authorised);
        _dispatcher.Applied = ReconciliationOutcomes.Settled;

        (await Reconcile("psp_1")).ShouldBe(ReconciliationOutcomes.Settled);

        _provider.Voids.ShouldBeEmpty();
        _provider.Refunds.ShouldBeEmpty();
    }

    private sealed class Dispatcher(List<string> steps) : IDispatcher
    {
        public string Applied { get; set; } = ReconciliationOutcomes.Pending;

        public Result<StartedPayment> Started { get; set; } = Result.Success(new StartedPayment(StartOutcomes.Started));

        public string Ended { get; set; } = ReconciliationOutcomes.Stale;

        public List<object> Sent { get; } = [];

        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default)
        {
            Sent.Add(command);
            steps.Add(command.GetType().Name);

            object answer = command switch
            {
                ApplyProviderStatusCommand => Result.Success(Applied),
                StartPaymentCommand => Started,
                EndUnansweredChecksCommand => Result.Success(Ended),
                RecordLateReturnCommand { InFlight: true } => Result.Success(ReconciliationOutcomes.Returning),
                RecordLateReturnCommand late => Result.Success(
                    late.Refusal is null ? ReconciliationOutcomes.Returned : ReconciliationOutcomes.Unreturned),
                _ => throw new NotSupportedException($"{command.GetType().Name} is not this handler's to send.")
            };

            return Task.FromResult((TResult)answer);
        }

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default) =>
            throw new NotSupportedException("The handler asks no query.");
    }
}
