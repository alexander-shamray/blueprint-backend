using Common.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Application.Reconciliation;
using Payments.Application.Reconciliation.ApplyProviderStatus;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-252: what a provider answers when asked is applied as what it reports is, under the lock.</summary>
public class ApplyProviderStatusHandlerTests
{
    private const string Reference = "psp_1";

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static readonly PaymentAction Redirect =
        new(PaymentAction.Redirect, "https://pay.invalid/1", Now.AddMinutes(15));

    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;

    public ApplyProviderStatusHandlerTests() => _intents = new RecordingIntents(_orders);

    private static ProviderPayment Answer(
        string status,
        decimal authorised = 42.10m,
        decimal captured = 0m,
        string currency = "EUR") =>
        new(Reference, status, authorised, captured, currency, []);

    private PaymentIntent Waiting()
    {
        PaymentIntent intent = PaymentIntent.Open(OrderId.New(), 42.10m, "EUR", "default", Now.AddMinutes(-5));
        intent.RequireAction(Reference, Redirect, Now.AddMinutes(-5));
        intent.ClearDomainEvents();
        _intents.Seed(intent);
        return intent;
    }

    private PaymentIntent Cancelled()
    {
        PaymentIntent intent = Waiting();
        intent.Cancel(Now.AddMinutes(-1));
        intent.ClearDomainEvents();
        _orders.Record = new PaymentOrderRecord(intent.Id, Guid.NewGuid(), 42.10m, "EUR", Now, Now.AddMinutes(-1));
        return intent;
    }

    private async Task<string> Apply(
        PaymentIntent intent,
        ProviderPayment? answer,
        bool closing = false,
        string reference = Reference)
    {
        ApplyProviderStatusHandler handler =
            new(_orders, _intents, new FixedClock(Now), NullLogger<ApplyProviderStatusHandler>.Instance);

        Result<string> result = await handler.HandleAsync(
            new ApplyProviderStatusCommand(intent.Id.Value, reference, answer, closing),
            TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        return result.Value;
    }

    [Fact]
    public async Task A_payment_its_provider_holds_authorised_is_settled()
    {
        PaymentIntent intent = Waiting();

        (await Apply(intent, Answer(ProviderPayment.Authorised))).ShouldBe(ReconciliationOutcomes.Settled);

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
        intent.NextCheckAt.ShouldBeNull();
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentAuthorisedDomainEvent(intent.Id, Reference, 42.10m, "EUR", Now));
        _orders.LockCalls.ShouldBe(1);
        _intents.GetCallsBeforeLock.ShouldBe(0);
    }

    [Theory]
    [InlineData(ProviderPayment.Declined)]
    [InlineData(ProviderPayment.Voided)]
    public async Task A_payment_its_provider_ended_is_declined(string status)
    {
        PaymentIntent intent = Waiting();

        (await Apply(intent, Answer(status))).ShouldBe(ReconciliationOutcomes.Settled);

        intent.Status.ShouldBe(PaymentIntentStatus.Declined);
        intent.DeclineReason.ShouldBe(DeclineReasons.DeclinedByProvider);
    }

    [Fact]
    public async Task A_payment_still_pending_at_its_provider_stays_owed_a_check()
    {
        PaymentIntent intent = Waiting();

        (await Apply(intent, Answer(ProviderPayment.Pending))).ShouldBe(ReconciliationOutcomes.Pending);

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
        intent.NextCheckAt.ShouldNotBeNull();
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_payment_its_provider_does_not_know_stays_owed_a_check()
    {
        PaymentIntent intent = Waiting();

        (await Apply(intent, null)).ShouldBe(ReconciliationOutcomes.Unknown);

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
        intent.NextCheckAt.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(42.11, "EUR")]
    [InlineData(42.10, "USD")]
    public async Task An_authorisation_for_other_money_moves_nothing(decimal amount, string currency)
    {
        PaymentIntent intent = Waiting();

        (await Apply(intent, Answer(ProviderPayment.Authorised, amount, currency: currency)))
            .ShouldBe(ReconciliationOutcomes.Mismatch);

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task Money_taken_in_one_step_is_not_applied_by_a_check()
    {
        PaymentIntent intent = Waiting();

        (await Apply(intent, Answer(ProviderPayment.Captured, captured: 42.10m)))
            .ShouldBe(ReconciliationOutcomes.Unapplied);

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
    }

    [Fact]
    public async Task A_captured_payment_owes_no_check_and_no_answer_moves_it()
    {
        // ADR-257: the loop claims nothing new, so an answer that finds a capture recorded is stale.
        PaymentIntent intent = Waiting();
        intent.Authorise(Reference, Now.AddMinutes(-2)).ShouldBeTrue();
        intent.Capture(42.10m, Now.AddMinutes(-1)).ShouldBeTrue();
        intent.ClearDomainEvents();

        (await Apply(intent, Answer(ProviderPayment.Captured, captured: 42.10m)))
            .ShouldBe(ReconciliationOutcomes.Stale);

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.NextCheckAt.ShouldBeNull();
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(ProviderPayment.Authorised)]
    [InlineData(ProviderPayment.Captured)]
    public async Task A_cancelled_payment_its_provider_holds_paid_is_reported_once(string status)
    {
        PaymentIntent intent = Cancelled();

        (await Apply(intent, Answer(status, captured: 42.10m))).ShouldBe(ReconciliationOutcomes.Late);

        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentReportedAfterCancellationDomainEvent(intent.Id, Reference, Now));
        intent.NextCheckAt.ShouldBe(Now);

        // ADR-255: the money is still there, so its return is still owed, and nobody is told twice.
        intent.ClearDomainEvents();
        (await Apply(intent, Answer(status, captured: 42.10m))).ShouldBe(ReconciliationOutcomes.ReturnOwed);
        intent.DomainEvents.ShouldBeEmpty();
        intent.NextCheckAt.ShouldBe(Now);
    }

    [Fact]
    public async Task A_late_payment_whose_return_is_recorded_is_asked_about_no_more()
    {
        PaymentIntent intent = Cancelled();
        intent.ReportPaidAfterCancellation(Now);
        intent.RecordReturnAfterCancellation(Now);

        (await Apply(intent, Answer(ProviderPayment.Authorised))).ShouldBe(ReconciliationOutcomes.Stale);
    }

    [Fact]
    public async Task A_late_payments_last_check_keeps_the_return_owed()
    {
        PaymentIntent intent = Cancelled();
        intent.ReportPaidAfterCancellation(Now);

        (await Apply(intent, Answer(ProviderPayment.Captured, captured: 42.10m), closing: true))
            .ShouldBe(ReconciliationOutcomes.ReturnOwed);

        intent.NextCheckAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_late_payment_its_provider_no_longer_holds_is_recorded_returned()
    {
        // A person voided it at the provider, or the authorisation lapsed: the money is back all the same.
        PaymentIntent intent = Cancelled();
        intent.ReportPaidAfterCancellation(Now);

        (await Apply(intent, Answer(ProviderPayment.Voided))).ShouldBe(ReconciliationOutcomes.Returned);

        intent.PaidAfterCancellationReturnedAt.ShouldBe(Now);
        intent.NextCheckAt.ShouldBeNull();
    }

    [Theory]
    [InlineData(ProviderPayment.Declined)]
    [InlineData(ProviderPayment.Voided)]
    public async Task A_cancelled_payment_its_provider_ended_owes_no_more_checks(string status)
    {
        PaymentIntent intent = Cancelled();

        (await Apply(intent, Answer(status))).ShouldBe(ReconciliationOutcomes.Closed);

        intent.NextCheckAt.ShouldBeNull();
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_cancelled_payment_still_pending_is_checked_until_the_last_check()
    {
        PaymentIntent intent = Cancelled();

        (await Apply(intent, Answer(ProviderPayment.Pending))).ShouldBe(ReconciliationOutcomes.Pending);
        intent.NextCheckAt.ShouldNotBeNull();

        (await Apply(intent, Answer(ProviderPayment.Pending), closing: true)).ShouldBe(ReconciliationOutcomes.Closed);
        intent.NextCheckAt.ShouldBeNull();
    }

    [Fact]
    public async Task A_cancelled_payments_last_check_ends_its_checks_whatever_it_could_not_apply()
    {
        PaymentIntent intent = Cancelled();

        (await Apply(intent, Answer("settling"), closing: true)).ShouldBe(ReconciliationOutcomes.Closed);

        intent.NextCheckAt.ShouldBeNull();
    }

    [Fact]
    public async Task A_cancelled_payments_last_check_still_reports_money_it_finds()
    {
        PaymentIntent intent = Cancelled();

        (await Apply(intent, Answer(ProviderPayment.Authorised), closing: true)).ShouldBe(ReconciliationOutcomes.Late);
    }

    [Fact]
    public async Task A_settled_payment_left_owing_a_check_by_an_older_release_owes_none_after_one_answer()
    {
        // A pod of the release before ADR-252 settles an intent and leaves NextCheckAt as it found it.
        PaymentIntent intent = PaymentIntent.Authorised(OrderId.New(), 42.10m, "EUR", "default", Reference, Now);
        intent.ClearDomainEvents();
        typeof(PaymentIntent).GetProperty(nameof(PaymentIntent.NextCheckAt))!.SetValue(intent, Now);
        _intents.Seed(intent);

        (await Apply(intent, Answer(ProviderPayment.Voided))).ShouldBe(ReconciliationOutcomes.Stale);

        intent.NextCheckAt.ShouldBeNull();
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_pending_payment_is_never_closed_by_a_last_check()
    {
        PaymentIntent intent = Waiting();

        (await Apply(intent, Answer(ProviderPayment.Pending), closing: true)).ShouldBe(ReconciliationOutcomes.Pending);

        intent.NextCheckAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task An_answer_for_a_reference_the_intent_no_longer_holds_is_stale()
    {
        PaymentIntent intent = Waiting();

        (await Apply(intent, Answer(ProviderPayment.Authorised), reference: "psp_other"))
            .ShouldBe(ReconciliationOutcomes.Stale);

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
    }

    [Fact]
    public async Task An_answer_for_a_payment_settled_meanwhile_is_stale()
    {
        PaymentIntent intent = Waiting();
        intent.Authorise(Reference, Now.AddSeconds(-1));
        intent.ClearDomainEvents();

        (await Apply(intent, Answer(ProviderPayment.Authorised))).ShouldBe(ReconciliationOutcomes.Stale);

        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_status_the_protocol_does_not_name_is_a_conflict()
    {
        PaymentIntent intent = Waiting();

        (await Apply(intent, Answer("settling"))).ShouldBe(ReconciliationOutcomes.Conflict);

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
    }
}
