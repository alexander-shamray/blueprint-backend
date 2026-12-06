using Common.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Payments.Application.Reconciliation;
using Payments.Application.Reconciliation.RecordLateReturn;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-255: what came of returning a late payment's money ends its checks, under the lock.</summary>
public class RecordLateReturnHandlerTests
{
    private const string Reference = "psp_1";

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;

    public RecordLateReturnHandlerTests() => _intents = new RecordingIntents(_orders);

    private PaymentIntent Cancelled(bool reported = true)
    {
        PaymentIntent intent = PaymentIntent.Open(OrderId.New(), 42.10m, "EUR", "default", Now.AddMinutes(-5));
        PaymentAction action = new(PaymentAction.Redirect, "https://pay.invalid/1", Now.AddMinutes(15));
        intent.RequireAction(Reference, action, Now.AddMinutes(-5));
        intent.Cancel(Now.AddMinutes(-1));

        if (reported)
            intent.ReportPaidAfterCancellation(Now.AddMinutes(-1));

        intent.ClearDomainEvents();
        _intents.Seed(intent);
        return intent;
    }

    private async Task<string> Record(PaymentIntent intent, string? refusal = null, string reference = Reference)
    {
        RecordLateReturnHandler handler =
            new(_orders, _intents, new FixedClock(Now), NullLogger<RecordLateReturnHandler>.Instance);

        Result<string> result = await handler.HandleAsync(
            new RecordLateReturnCommand(intent.Id.Value, reference, refusal),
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
    public async Task A_refused_return_ends_the_checks_and_records_no_return()
    {
        PaymentIntent intent = Cancelled();

        (await Record(intent, "refund_window_closed")).ShouldBe(ReconciliationOutcomes.Unreturned);

        intent.PaidAfterCancellationReturnedAt.ShouldBeNull();
        intent.NextCheckAt.ShouldBeNull();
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
    public async Task An_order_with_no_payment_is_stale()
    {
        RecordLateReturnHandler handler =
            new(_orders, _intents, new FixedClock(Now), NullLogger<RecordLateReturnHandler>.Instance);

        Result<string> result = await handler.HandleAsync(
            new RecordLateReturnCommand(Guid.NewGuid(), Reference, null),
            TestContext.Current.CancellationToken);

        result.Value.ShouldBe(ReconciliationOutcomes.Stale);
    }
}
