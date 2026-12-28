using Common.Application;
using Payments.Application.Reconciliation;
using Payments.Application.Reconciliation.EndUnansweredChecks;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-253: the last check of a cancelled payment that recorded no reference ends its checks.</summary>
public class EndUnansweredChecksHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);

    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;

    public EndUnansweredChecksHandlerTests() => _intents = new RecordingIntents(_orders);

    private async Task<string> End(PaymentIntent? intent)
    {
        if (intent is not null)
            _intents.Seed(intent);

        Result<string> result = await new EndUnansweredChecksHandler(_orders, _intents).HandleAsync(
            new EndUnansweredChecksCommand(intent?.Id ?? PaymentIntentId.First(OrderId.New())),
            TestContext.Current.CancellationToken);

        return result.Value;
    }

    private static PaymentIntent Opened() => PaymentIntent.Open(
        PaymentIntentId.First(OrderId.New()),
        42.10m,
        "EUR",
        "default",
        Now);

    [Fact]
    public async Task A_cancelled_payment_with_no_reference_is_checked_no_more()
    {
        PaymentIntent intent = Opened();
        intent.Cancel(Now);

        (await End(intent)).ShouldBe(ReconciliationOutcomes.Closed);

        intent.NextCheckAt.ShouldBeNull();
        intent.Status.ShouldBe(PaymentIntentStatus.Cancelled);
    }

    [Fact]
    public async Task A_payment_that_gained_a_reference_keeps_its_checks()
    {
        // The Start this check issued again was answered: the next check asks by that reference (ADR-252).
        PaymentIntent intent = Opened();
        intent.RequireAction("psp_1", new PaymentAction("redirect", "https://psp.example/1", Now.AddHours(1)), Now);
        intent.Cancel(Now);

        (await End(intent)).ShouldBe(ReconciliationOutcomes.Stale);

        intent.NextCheckAt.ShouldBe(Now);
    }

    [Fact]
    public async Task A_pending_payment_keeps_its_checks()
    {
        PaymentIntent intent = Opened();

        (await End(intent)).ShouldBe(ReconciliationOutcomes.Stale);

        intent.NextCheckAt.ShouldBe(Now);
    }

    [Fact]
    public async Task An_ended_attempt_that_has_not_said_so_keeps_its_checks()
    {
        // The last check by the payment's age may come seconds after the end, while a Start is still in flight.
        PaymentIntent intent = Opened();
        intent.EndAttempt(Now, settled: false).ShouldBeTrue();

        (await End(intent)).ShouldBe(ReconciliationOutcomes.Stale);

        intent.NextCheckAt.ShouldNotBeNull();
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_ended_attempt_that_has_said_so_is_checked_no_more()
    {
        PaymentIntent intent = Opened();
        intent.EndAttempt(Now, settled: false).ShouldBeTrue();
        intent.SettleEndedAttempt(Now.AddMinutes(1)).ShouldBeTrue();

        (await End(intent)).ShouldBe(ReconciliationOutcomes.Closed);

        intent.NextCheckAt.ShouldBeNull();
        intent.IsSettledAttempt.ShouldBeTrue();
    }

    [Fact]
    public async Task A_payment_that_owes_no_check_is_left_as_it_is()
    {
        PaymentIntent intent = Opened();
        intent.Cancel(Now);
        intent.StopChecking();

        (await End(intent)).ShouldBe(ReconciliationOutcomes.Stale);
    }

    [Fact]
    public async Task An_order_with_no_payment_is_stale()
    {
        (await End(null)).ShouldBe(ReconciliationOutcomes.Stale);
    }
}
