using Microsoft.Extensions.Logging.Abstractions;
using Payments.Application.Provider;
using Payments.Application.Refunds.AskSavedRefund;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Payments.Domain.Refunds.Events;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-406: a refund saved by the unit that decided it is asked for by one after, until it is answered.
/// </summary>
public class AskSavedRefundHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;
    private readonly RecordingRefunds _refunds;
    private readonly RecordingProvider _provider = new();
    private readonly OrderId _order = OrderId.New();

    public AskSavedRefundHandlerTests()
    {
        _intents = new RecordingIntents(_orders);
        _refunds = new RecordingRefunds(_orders);
    }

    private async Task<AskedRefund?> AskAsync(params Guid[] refused) =>
        (await new AskSavedRefundHandler(
                _orders,
                _intents,
                _refunds,
                new OneChannel(_provider),
                new FixedClock(Now),
                NullLogger<AskSavedRefundHandler>.Instance)
            .HandleAsync(new AskSavedRefundCommand(_order.Value, refused), TestContext.Current.CancellationToken))
        .Value;

    private PaymentIntent Captured(int sequence)
    {
        PaymentIntent intent = PaymentIntent.Authorised(
            new PaymentIntentId(_order, sequence),
            40m,
            "EUR",
            "default",
            $"psp_{sequence}",
            Now.AddHours(-1));
        intent.Capture(40m, Now.AddMinutes(-30)).ShouldBeTrue();
        intent.ClearDomainEvents();
        _intents.Seed(intent);
        return intent;
    }

    private Refund Saved(PaymentIntent payment, decimal amount = 2m, bool awaitsAnswer = true)
    {
        Refund refund = Refund.Requested(
            RefundId.New(),
            payment.Id,
            payment.Reference!,
            amount,
            "EUR",
            DeclineReasons.OrderAmended,
            Now.AddMinutes(-5),
            awaitsAnswer: awaitsAnswer);
        _refunds.Seed(refund);
        return refund;
    }

    [Fact]
    public async Task The_newest_payments_refund_is_asked_for_first_as_it_was_saved_and_under_the_lock()
    {
        Saved(Captured(0));
        Refund newest = Saved(Captured(1), 3m);

        (await AskAsync()).ShouldBe(new AskedRefund(newest.Id.Value, null));

        _provider.Refunds.ShouldHaveSingleItem()
            .ShouldBe(new RefundRequest(newest.Id.Value, "psp_1", 3m, "EUR", DeclineReasons.OrderAmended));
        newest.Status.ShouldBe(RefundStatus.Succeeded);
        newest.SettledAt.ShouldBe(Now);
        newest.DomainEvents.ShouldHaveSingleItem().ShouldBe(
            new PaymentRefundedDomainEvent(_order, newest.Id, "default", "psp_1", 3m, "EUR", Now, Sequence: 1));
        _intents.GetCallsBeforeLock.ShouldBe(0);
        _refunds.ReadsBeforeLock.ShouldBe(0);
    }

    [Fact]
    public async Task A_refund_its_provider_has_answered_for_is_not_asked_for_again()
    {
        Saved(Captured(0), awaitsAnswer: false);

        (await AskAsync()).ShouldBeNull();

        _provider.Refunds.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_refund_the_provider_only_accepts_is_checked_later_and_not_asked_for_again()
    {
        PaymentIntent intent = Captured(0);
        Refund refund = Saved(intent);
        _provider.RefundAnswer = new RefundResult.Accepted();

        await AskAsync();
        (await AskAsync()).ShouldBeNull();

        refund.Status.ShouldBe(RefundStatus.Accepted);
        refund.DomainEvents.ShouldBeEmpty("ADR-258: PaymentRefunded waits for the money");
        intent.NextCheckAt.ShouldNotBeNull("nobody else asks what became of it");
        _provider.Refunds.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_refund_the_provider_declines_failed()
    {
        Refund refund = Saved(Captured(0));
        _provider.RefundAnswer = new RefundResult.Declined("refund_window_closed");

        await AskAsync();

        refund.Status.ShouldBe(RefundStatus.Failed);
        refund.FailureReason.ShouldBe("refund_window_closed");
        refund.DomainEvents.ShouldHaveSingleItem().ShouldBe(
            new PaymentRefundFailedDomainEvent(_order, refund.Id, "refund_window_closed", Now));
    }

    [Fact]
    public async Task A_provider_that_cannot_answer_throws_and_the_refund_is_still_to_ask_for()
    {
        Refund refund = Saved(Captured(0));
        _provider.RefundFault = new PaymentProviderUnavailableException("down");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => AskAsync());

        refund.AwaitsAnswer.ShouldBeTrue();
        refund.Status.ShouldBe(RefundStatus.Accepted);
    }

    [Fact]
    public async Task A_refund_refused_as_another_request_keeps_its_row_and_is_passed_over_by_the_next_ask()
    {
        Refund first = Saved(Captured(0));
        Refund mismatched = Saved(Captured(1));
        _provider.MismatchedReference = "psp_1";

        AskedRefund asked = (await AskAsync()).ShouldNotBeNull();
        asked.RefundId.ShouldBe(mismatched.Id.Value);
        asked.Fault.ShouldNotBeNull();
        mismatched.AwaitsAnswer.ShouldBeTrue();
        mismatched.Status.ShouldBe(RefundStatus.Accepted, "its amount is not anyone's to refund again");

        (await AskAsync(mismatched.Id.Value)).ShouldBe(new AskedRefund(first.Id.Value, null));
        (await AskAsync(mismatched.Id.Value)).ShouldBeNull();
    }
}
