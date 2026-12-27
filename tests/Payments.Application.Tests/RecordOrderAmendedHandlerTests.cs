using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Orders;
using Payments.Application.Orders.RecordOrderAmended;
using Payments.Application.Provider;
using Payments.Application.Refunds.AskSavedRefund;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Payments.Domain.Refunds.Events;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-322: an amendment replaces the total under the lock and refunds what the capture keeps above.</summary>
public class RecordOrderAmendedHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;
    private readonly RecordingRefunds _refunds;
    private readonly RecordingProvider _provider = new();
    private readonly ListLogger _log = new();
    private readonly OrderId _order = OrderId.New();

    public RecordOrderAmendedHandlerTests()
    {
        _intents = new RecordingIntents(_orders);
        _refunds = new RecordingRefunds(_orders);
        _orders.Record = new PaymentOrderRecord(
            _order,
            Guid.CreateVersion7(),
            42.10m,
            "EUR",
            Now.AddHours(-1),
            null,
            AuthorisationAmount: 45m);
    }

    private async Task AmendAsync(int revision, decimal total, int? supplement = null)
    {
        await DecideAsync(revision, total, supplement);
        await AskAsync();
    }

    private async Task AskAsync()
    {
        AskSavedRefundHandler asker = new(
            _orders,
            _intents,
            _refunds,
            new OneChannel(_provider),
            new FixedClock(Now),
            _log);

        while ((await asker.HandleAsync(
            new AskSavedRefundCommand(_order.Value, []),
            TestContext.Current.CancellationToken)).Value is not null)
        {
        }
    }

    // One unit: an order with its first payment alone needs no second.
    private async Task DecideAsync(int revision, decimal total, int? supplement = null)
    {
        Result<AmendedReturn?> amended = await new RecordOrderAmendedHandler(
                _orders,
                _intents,
                _refunds,
                new OneChannel(_provider),
                new FixedClock(Now),
                _log)
            .HandleAsync(
                new RecordOrderAmendedCommand(_order.Value, revision, total, "EUR", supplement),
                TestContext.Current.CancellationToken);

        amended.Value.ShouldBeNull();
    }

    private PaymentIntent Authorised()
    {
        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(_order),
            45m,
            "EUR",
            "default",
            "psp_1",
            Now.AddHours(-1));
        intent.ClearDomainEvents();
        _intents.Seed(intent);
        return intent;
    }

    private PaymentIntent Captured(decimal taken)
    {
        PaymentIntent intent = Authorised();
        intent.Capture(taken, Now.AddMinutes(-30)).ShouldBeTrue();
        intent.ClearDomainEvents();
        return intent;
    }

    [Fact]
    public async Task Before_the_capture_the_total_is_replaced_and_nobody_is_asked()
    {
        Authorised();

        await AmendAsync(1, 39.50m);

        _orders.Amended.ShouldBe([(1, 39.50m)]);
        _orders.Record!.TotalAmount.ShouldBe(39.50m, "despatch captures the record's total (ADR-257)");
        _orders.Record.AuthorisationAmount.ShouldBe(45m, "what was held does not move");
        _provider.Refunds.ShouldBeEmpty();
        _provider.CapabilityReads.ShouldBe(0);
    }

    [Fact]
    public async Task The_lock_is_taken_before_the_intent_is_read()
    {
        Captured(42.10m);

        await DecideAsync(1, 40m);

        _orders.LockCalls.ShouldBe(1);
        _intents.GetCallsBeforeLock.ShouldBe(0);
        _refunds.ReadsBeforeLock.ShouldBe(0);
    }

    [Fact]
    public async Task A_revision_already_recorded_or_passed_changes_nothing()
    {
        Authorised();
        await AmendAsync(2, 38m);

        await AmendAsync(2, 38m);
        await AmendAsync(1, 41m);

        _orders.Amended.ShouldBe([(2, 38m)], "a late revision would undo the later one");
        _orders.Record!.TotalAmount.ShouldBe(38m);
    }

    [Fact]
    public async Task An_amendment_before_the_placement_is_recorded_at_its_revision()
    {
        // §9.4 orders nothing between two deliveries; the store keeps the amended total over a later placement.
        _orders.Record = null;

        await AmendAsync(1, 39.50m);

        _orders.Record.ShouldNotBeNull().TotalAmount.ShouldBe(39.50m);
        _orders.Record.Revision.ShouldBe(1);
    }

    [Fact]
    public async Task A_lower_total_after_the_capture_is_refunded_for_the_difference_under_the_revisions_id()
    {
        PaymentIntent intent = Captured(42.10m);

        await AmendAsync(3, 39.60m);

        Guid id = RefundRequest.AmendmentRefundId(intent.RefundIdKey, 3);
        _provider.Refunds.ShouldHaveSingleItem()
            .ShouldBe(new RefundRequest(id, "psp_1", 2.50m, "EUR", DeclineReasons.OrderAmended));

        Refund row = _refunds.Added.ShouldHaveSingleItem();
        row.Id.ShouldBe(new RefundId(id));
        row.Kind.ShouldBe(RefundKind.Refund);
        row.Status.ShouldBe(RefundStatus.Succeeded);
        row.Reason.ShouldBe(DeclineReasons.OrderAmended);
        row.DomainEvents.ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundedDomainEvent(_order, row.Id, "default", "psp_1", 2.50m, "EUR", Now));
        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
    }

    [Fact]
    public async Task The_refund_is_saved_by_the_unit_that_decides_it_and_its_provider_is_not_asked_there()
    {
        PaymentIntent intent = Captured(42.10m);

        await DecideAsync(3, 39.60m);

        _provider.Refunds.ShouldBeEmpty();
        Refund saved = _refunds.Added.ShouldHaveSingleItem();
        saved.AwaitsAnswer.ShouldBeTrue();
        saved.Status.ShouldBe(RefundStatus.Accepted);
        Refund.Refundable(intent, _refunds.Rows).ShouldBe(39.60m, "whatever comes next counts it");
    }

    [Fact]
    public async Task A_refund_whose_answer_was_lost_is_counted_by_a_later_amendment_and_each_sum_goes_back_once()
    {
        PaymentIntent intent = Captured(42.10m);
        await DecideAsync(1, 40m);
        _provider.RefundFault = new PaymentProviderUnavailableException("The answer was lost.");
        await Should.ThrowAsync<PaymentProviderUnavailableException>(AskAsync);
        _provider.RefundFault = null;

        await AmendAsync(2, 38m);
        await AmendAsync(1, 40m);

        _provider.Refunds.Select(r => (r.RefundId, r.Amount)).ShouldBe(
        [
            (RefundRequest.AmendmentRefundId(intent.RefundIdKey, 1), 2.10m),
            (RefundRequest.AmendmentRefundId(intent.RefundIdKey, 2), 2m)
        ]);
        Refund.Refundable(intent, _refunds.Rows).ShouldBe(38m);
    }

    [Fact]
    public async Task What_is_refunded_is_measured_against_what_the_capture_still_keeps()
    {
        // An operator's refund already returned some; only the excess over the new total goes back.
        Captured(42.10m);
        _refunds.Seed(Refund.Requested(
            RefundId.New(),
            PaymentIntentId.First(_order),
            "psp_1",
            1.10m,
            "EUR",
            "goodwill",
            Now));

        await AmendAsync(1, 40m);

        _provider.Refunds.ShouldHaveSingleItem().Amount.ShouldBe(1m);
    }

    [Fact]
    public async Task A_supplement_taken_before_its_amendment_is_applied_is_not_returned_by_another()
    {
        // ADR-387: a one-step channel has the supplement's money before Ordering has applied what it pays for.
        PaymentIntent first = Captured(42.10m);
        TakenSupplement();

        await AmendAsync(1, 40m);

        RefundRequest refund = _provider.Refunds.ShouldHaveSingleItem();
        refund.Reference.ShouldBe(first.Reference);
        refund.Amount.ShouldBe(2.10m);
    }

    [Fact]
    public async Task A_supplement_applied_after_a_later_revision_is_settled_against_that_revisions_total()
    {
        // Revision 2 came first and could not count the supplement: 42.10 and 5.00 are kept, and 44.10 is due.
        Captured(42.10m);
        PaymentIntent supplement = TakenSupplement();
        await AmendAsync(2, 44.10m);
        _provider.Refunds.ShouldBeEmpty();

        await AmendAsync(1, 47.10m, supplement: 1);
        await AmendAsync(1, 47.10m, supplement: 1);

        RefundRequest refund = _provider.Refunds.ShouldHaveSingleItem("a redelivery finds the refund made");
        refund.Reference.ShouldBe(supplement.Reference);
        refund.Amount.ShouldBe(3m);
        _orders.Record!.TotalAmount.ShouldBe(44.10m);
    }

    private PaymentIntent TakenSupplement()
    {
        PaymentIntent supplement = PaymentIntent.Open(
            new PaymentIntentId(_order, 1),
            5m,
            "EUR",
            "default",
            Now.AddMinutes(-5));
        supplement.TakeInOneStep("psp_2", Now.AddMinutes(-1)).ShouldBeTrue();
        supplement.ClearDomainEvents();
        _intents.Seed(supplement);
        _orders.Record = _orders.Record! with { Supplements = [new PaymentSupplement(1, 5m, "EUR", null)] };
        return supplement;
    }

    [Fact]
    public async Task A_total_the_capture_already_keeps_returns_nothing()
    {
        Captured(40m);

        await AmendAsync(1, 40m);

        _provider.Refunds.ShouldBeEmpty();
        _refunds.Added.ShouldBeEmpty();
        _log.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_higher_total_after_the_capture_is_logged_for_a_person_and_nothing_is_taken_or_published()
    {
        PaymentIntent intent = Captured(40m);

        await AmendAsync(1, 41m);

        _orders.Record!.TotalAmount.ShouldBe(41m);
        _provider.Refunds.ShouldBeEmpty();
        _provider.Captures.ShouldBeEmpty();
        intent.DomainEvents.ShouldBeEmpty("no capture failed, so nothing is published (ADR-322)");
        _log.Errors.ShouldHaveSingleItem().ShouldContain("amended_above_capture");
    }

    [Fact]
    public async Task A_channel_that_refunds_only_in_full_returns_nothing_and_says_so()
    {
        Captured(42.10m);
        _provider.PartialRefund = false;

        await AmendAsync(1, 40m);

        _provider.Refunds.ShouldBeEmpty();
        _refunds.Added.ShouldBeEmpty();
        _log.Errors.ShouldHaveSingleItem().ShouldContain("payment.refund.partial_unsupported");
    }

    [Fact]
    public async Task A_refund_the_provider_declines_is_a_failed_row_and_an_error()
    {
        Captured(42.10m);
        _provider.RefundAnswer = new RefundResult.Declined("insufficient_funds");

        await AmendAsync(1, 40m);

        _refunds.Added.ShouldHaveSingleItem().Status.ShouldBe(RefundStatus.Failed);
        _log.Errors.ShouldHaveSingleItem().ShouldContain("insufficient_funds");
    }

    [Fact]
    public async Task A_refund_id_another_refund_holds_is_not_replayed_and_is_logged()
    {
        PaymentIntent intent = Captured(42.10m);
        OrderId other = OrderId.New();
        _refunds.Seed(
            Refund.Requested(
                new RefundId(RefundRequest.AmendmentRefundId(intent.RefundIdKey, 1)),
                PaymentIntentId.First(other),
                "psp_9",
                1m,
                "EUR",
                "goodwill",
                Now));

        await AmendAsync(1, 40m);

        _provider.Refunds.ShouldBeEmpty();
        _refunds.Added.ShouldBeEmpty();
        _log.Errors.ShouldHaveSingleItem().ShouldContain("payment.refund.id_in_use");
    }

    [Fact]
    public async Task A_cancelled_order_records_the_total_and_returns_nothing_more()
    {
        Captured(42.10m);
        _orders.Record = _orders.Record! with { CancelledAt = Now.AddMinutes(-5) };

        await AmendAsync(1, 30m);

        _orders.Amended.ShouldHaveSingleItem();
        _provider.Refunds.ShouldBeEmpty("the cancellation returned what was taken (ADR-257)");
        _log.Errors.ShouldBeEmpty();
    }

    [Fact]
    public void Each_revision_has_a_refund_id_of_its_own_that_no_other_payment_refund_takes()
    {
        Guid order = _order.Value;
        PaymentIntent payment = PaymentIntent.Authorised(
            PaymentIntentId.First(_order),
            42.10m,
            "EUR",
            "default",
            "psp_1",
            Now);
        Guid first = RefundRequest.AmendmentRefundId(payment.RefundIdKey, 1);

        RefundRequest.AmendmentRefundId(payment.RefundIdKey, 1).ShouldBe(first, "a retried unit replays the refund");
        RefundRequest.AmendmentRefundId(payment.RefundIdKey, 2).ShouldNotBe(first);
        RefundRequest.OrdersReserving(first).ShouldNotContain(order);
    }

    [Fact]
    public void An_amendments_refund_id_cannot_be_worked_out_from_the_order()
    {
        // ADR-325: the same order and revision under another payment's key give another id.
        PaymentIntent payment = PaymentIntent.Authorised(
            PaymentIntentId.First(_order),
            42.10m,
            "EUR",
            "default",
            "psp_1",
            Now);
        PaymentIntent again = PaymentIntent.Authorised(
            PaymentIntentId.First(_order),
            42.10m,
            "EUR",
            "default",
            "psp_1",
            Now);

        RefundRequest.AmendmentRefundId(again.RefundIdKey, 1)
            .ShouldNotBe(RefundRequest.AmendmentRefundId(payment.RefundIdKey, 1));
    }

    private sealed class ListLogger : ILogger<RecordOrderAmendedHandler>, ILogger<AskSavedRefundHandler>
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
