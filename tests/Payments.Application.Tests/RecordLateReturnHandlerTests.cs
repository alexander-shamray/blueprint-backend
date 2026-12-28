using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Provider;
using Payments.Application.Reconciliation;
using Payments.Application.Reconciliation.RecordLateReturn;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Payments.Domain.Refunds.Events;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-255: what came of returning a late payment's money is recorded under the lock.</summary>
public class RecordLateReturnHandlerTests
{
    private const string Reference = "psp_1";

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;
    private readonly RecordingRefunds _refunds = new();
    private readonly ErrorLogger _errors = new();

    public RecordLateReturnHandlerTests() => _intents = new RecordingIntents(_orders);

    private PaymentIntent Cancelled(bool reported = true)
    {
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(OrderId.New()),
            42.10m,
            "EUR",
            "default",
            Now.AddMinutes(-5));
        PaymentAction action = new(PaymentAction.Redirect, "https://pay.invalid/1", Now.AddMinutes(15));
        intent.RequireAction(Reference, action, Now.AddMinutes(-5));
        intent.Cancel(Now.AddMinutes(-1));

        if (reported)
            intent.ReportPaidAfterCancellation(Now.AddMinutes(-1));

        intent.ClearDomainEvents();
        _intents.Seed(intent);
        return intent;
    }

    private async Task<string> Record(
        PaymentIntent intent,
        string? refusal = null,
        string reference = Reference,
        LateRefund? refund = null,
        bool inFlight = false)
    {
        RecordLateReturnHandler handler =
            new(_orders, _intents, _refunds, new FixedClock(Now), _errors);

        Result<string> result = await handler.HandleAsync(
            new RecordLateReturnCommand(intent.Id, reference, refusal, refund, inFlight),
            TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        return result.Value;
    }

    [Fact]
    public async Task Money_that_went_back_is_recorded_and_checked_no_more()
    {
        PaymentIntent intent = Cancelled();

        (await Record(intent)).ShouldBe(ReconciliationOutcomes.Returned);

        intent.PaidAfterCancellationReturnedAt.ShouldBe(Now);
        intent.NextCheckAt.ShouldBeNull();
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_refused_return_is_recorded_as_none_and_the_checks_go_on_until_the_money_is_back()
    {
        PaymentIntent intent = Cancelled();

        (await Record(intent, "refund_window_closed")).ShouldBe(ReconciliationOutcomes.Unreturned);
        (await Record(intent, "refund_refused")).ShouldBe(ReconciliationOutcomes.Unreturned);

        // ADR-261: what the alert counts is each check that finds the money still held.
        intent.PaidAfterCancellationReturnedAt.ShouldBeNull();
        intent.NextCheckAt.ShouldNotBeNull();

        (await Record(intent)).ShouldBe(ReconciliationOutcomes.Returned);
        intent.NextCheckAt.ShouldBeNull();
    }

    [Fact]
    public async Task Late_money_of_an_ended_attempt_that_is_refused_back_is_an_error_and_its_refund_says_repriced()
    {
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(OrderId.New()),
            42.10m,
            "EUR",
            "default",
            Now.AddMinutes(-5));
        PaymentAction action = new(PaymentAction.Redirect, "https://pay.invalid/1", Now.AddMinutes(15));
        intent.RequireAction(Reference, action, Now.AddMinutes(-5));
        intent.EndAttempt(Now.AddMinutes(-1), settled: true).ShouldBeTrue();
        intent.ReportPaidAfterCancellation(Now).ShouldBeTrue();
        intent.ClearDomainEvents();
        _intents.Seed(intent);

        (await Record(
            intent,
            "refund_window_closed",
            refund: new LateRefund(42.10m, "EUR", ProviderRefund.Failed))).ShouldBe(ReconciliationOutcomes.Unreturned);

        _errors.Errors.ShouldHaveSingleItem().ShouldContain("refund_window_closed");
        Refund row = _refunds.Added.ShouldHaveSingleItem();
        row.Reason.ShouldBe(DeclineReasons.Repriced);
        row.Status.ShouldBe(RefundStatus.Failed);
        intent.OwesReturn.ShouldBeTrue();
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    public async Task Late_money_of_an_ended_attempt_names_the_attempt_it_was_taken_for(int attempt, bool returned)
    {
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(OrderId.New(), attempt),
            42.10m,
            "EUR",
            "default",
            Now.AddMinutes(-5));
        PaymentAction action = new(PaymentAction.Redirect, "https://pay.invalid/1", Now.AddMinutes(15));
        intent.RequireAction(Reference, action, Now.AddMinutes(-5));
        intent.EndAttempt(Now.AddMinutes(-1), settled: true).ShouldBeTrue();
        intent.ReportPaidAfterCancellation(Now).ShouldBeTrue();
        _intents.Seed(intent);

        await Record(
            intent,
            returned ? null : "refund_window_closed",
            refund: new LateRefund(42.10m, "EUR", returned ? ProviderRefund.Succeeded : ProviderRefund.Failed));

        object raised = _refunds.Added.ShouldHaveSingleItem().DomainEvents.ShouldHaveSingleItem();
        int? named = raised is PaymentRefundedDomainEvent refunded
            ? refunded.EndedAttempt
            : raised.ShouldBeOfType<PaymentRefundFailedDomainEvent>().EndedAttempt;
        named.ShouldBe(attempt);
    }

    [Fact]
    public async Task A_payment_that_owes_no_return_is_left_as_it_is()
    {
        PaymentIntent intent = Cancelled(reported: false);

        (await Record(intent)).ShouldBe(ReconciliationOutcomes.Stale);

        intent.PaidAfterCancellationReturnedAt.ShouldBeNull();
        intent.NextCheckAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_return_recorded_twice_changes_nothing_the_second_time()
    {
        PaymentIntent intent = Cancelled();

        await Record(intent);
        (await Record(intent)).ShouldBe(ReconciliationOutcomes.Stale);
    }

    [Fact]
    public async Task A_return_of_another_reference_is_not_this_intents()
    {
        PaymentIntent intent = Cancelled();

        (await Record(intent, reference: "psp_2")).ShouldBe(ReconciliationOutcomes.Stale);

        intent.NextCheckAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_late_refund_that_came_back_is_a_succeeded_row_under_its_own_id_and_one_event()
    {
        PaymentIntent intent = Cancelled();
        LateRefund late = new(42.10m, "EUR", ProviderRefund.Succeeded);

        (await Record(intent, refund: late)).ShouldBe(ReconciliationOutcomes.Returned);
        (await Record(intent, refund: late)).ShouldBe(ReconciliationOutcomes.Stale, "the checks have ended");

        Refund row = _refunds.Added.ShouldHaveSingleItem();
        row.Id.ShouldBe(new RefundId(RefundRequest.LateRefundId(intent.Order.Value)));
        row.Kind.ShouldBe(RefundKind.Refund);
        row.Status.ShouldBe(RefundStatus.Succeeded);
        row.Reason.ShouldBe(DeclineReasons.OrderCancelled);
        row.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundedDomainEvent(intent.Order, row.Id, "default", Reference, 42.10m, "EUR", Now));
    }

    [Fact]
    public async Task A_late_refund_in_flight_is_a_row_that_waits_and_the_checks_go_on()
    {
        PaymentIntent intent = Cancelled();
        LateRefund late = new(42.10m, "EUR", ProviderRefund.Accepted);

        (await Record(intent, refund: late, inFlight: true)).ShouldBe(ReconciliationOutcomes.Returning);
        (await Record(intent, refund: late, inFlight: true)).ShouldBe(ReconciliationOutcomes.Returning);

        Refund row = _refunds.Added.ShouldHaveSingleItem();
        row.Status.ShouldBe(RefundStatus.Accepted);
        row.DomainEvents.ShouldBeEmpty();
        intent.NextCheckAt.ShouldNotBeNull();

        // And the check that finds it settled moves the same row.
        (await Record(intent, refund: late with { Status = ProviderRefund.Succeeded }))
            .ShouldBe(ReconciliationOutcomes.Returned);
        _refunds.Added.ShouldHaveSingleItem().Status.ShouldBe(RefundStatus.Succeeded);
    }

    [Fact]
    public async Task A_late_refund_that_failed_is_a_failed_row_and_a_report_for_a_person()
    {
        PaymentIntent intent = Cancelled();
        LateRefund late = new(42.10m, "EUR", ProviderRefund.Failed);

        (await Record(intent, "refund_window_closed", refund: late)).ShouldBe(ReconciliationOutcomes.Unreturned);

        Refund row = _refunds.Added.ShouldHaveSingleItem();
        row.Status.ShouldBe(RefundStatus.Failed);
        row.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundFailedDomainEvent(intent.Order, row.Id, "refund_window_closed", Now));

        // ADR-261: the next check reads the same failure, and says it to nobody twice.
        (await Record(intent, "refund_failed", refund: late)).ShouldBe(ReconciliationOutcomes.Unreturned);
        _refunds.Added.ShouldHaveSingleItem().DomainEvents.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_late_refund_for_a_payment_the_intent_does_not_hold_is_no_row()
    {
        PaymentIntent intent = Cancelled();

        (await Record(intent, reference: "psp_2", refund: new LateRefund(1m, "EUR", ProviderRefund.Succeeded)))
            .ShouldBe(ReconciliationOutcomes.Stale);

        _refunds.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_order_with_no_payment_is_stale()
    {
        RecordLateReturnHandler handler =
            new(_orders, _intents, _refunds, new FixedClock(Now), _errors);

        Result<string> result = await handler.HandleAsync(
            new RecordLateReturnCommand(PaymentIntentId.First(new OrderId(Guid.NewGuid())), Reference, null),
            TestContext.Current.CancellationToken);

        result.Value.ShouldBe(ReconciliationOutcomes.Stale);
    }

    /// <summary>Keeps the lines logged as errors, which are the ones a person is called by.</summary>
    private sealed class ErrorLogger : ILogger<RecordLateReturnHandler>
    {
        public List<string> Errors { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error)
                Errors.Add(formatter(state, exception));
        }
    }
}
