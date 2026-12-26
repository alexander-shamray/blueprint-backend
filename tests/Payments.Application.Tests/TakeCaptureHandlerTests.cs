using Common.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Payments.Application.Intents.TakeCapture;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Payments.Domain.Refunds.Events;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-257's capture: one call under the order's lock, by the status the intent is found in.</summary>
public class TakeCaptureHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;
    private readonly RecordingProvider _provider = new();
    private readonly RecordingRefunds _refunds = new();
    private readonly OrderId _order = OrderId.New();

    public TakeCaptureHandlerTests()
    {
        _intents = new RecordingIntents(_orders);
        _orders.Record = new PaymentOrderRecord(_order, Guid.CreateVersion7(), 42.10m, "EUR", Now.AddHours(-1), null);
    }

    private TakeCaptureHandler Handler() =>
        new(
            _orders,
            _intents,
            _refunds,
            new OneChannel(_provider),
            new FixedClock(Now),
            NullLogger<TakeCaptureHandler>.Instance);

    private Task<Result<CaptureOutcome>> CaptureAsync(decimal? amount = null, string? currency = null) =>
        Handler().HandleAsync(
            new TakeCaptureCommand(PaymentIntentId.First(_order), amount, currency),
            TestContext.Current.CancellationToken);

    private static decimal Stated(PaymentIntent intent) =>
        intent.DomainEvents.OfType<PaymentCapturedDomainEvent>().ShouldHaveSingleItem().Returning;

    private PaymentIntent Authorised()
    {
        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(_order), 42.10m, "EUR", "default", "psp_1", Now.AddMinutes(-30));
        intent.ClearDomainEvents();
        _intents.Seed(intent);
        return intent;
    }

    [Fact]
    public async Task A_dispatch_captures_the_orders_total_under_the_orders_key()
    {
        PaymentIntent intent = Authorised();

        (await CaptureAsync()).Value.ShouldBe(new CaptureOutcome("default", CaptureOutcome.Captured));

        CaptureRequest request = _provider.Captures.ShouldHaveSingleItem();
        request.ShouldBe(new CaptureRequest(PaymentIntentId.First(_order).Key, "psp_1", 42.10m, "EUR"));
        request.IdempotencyKey.ShouldBe($"capture:{_order.Value}");
        _provider.CapabilityReads.ShouldBe(0, "a capture of everything held asks nothing first");

        intent.Status.ShouldBe(PaymentIntentStatus.Captured);
        intent.CapturedAmount.ShouldBe(42.10m);
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentCapturedDomainEvent(_order, "default", "psp_1", 42.10m, "EUR", Now));
    }

    [Fact]
    public async Task The_orders_lock_is_taken_before_the_intent_is_read()
    {
        Authorised();

        await CaptureAsync();

        _orders.LockCalls.ShouldBe(1);
        _intents.GetCallsBeforeLock.ShouldBe(0, "the lock is what serialises a capture against a cancellation");
    }

    [Fact]
    public async Task A_lower_amount_is_captured_where_the_channel_takes_part()
    {
        PaymentIntent intent = Authorised();

        (await CaptureAsync(40m, "EUR")).IsSuccess.ShouldBeTrue();

        _provider.Captures.ShouldHaveSingleItem().Amount.ShouldBe(40m);
        intent.CapturedAmount.ShouldBe(40m);
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentCapturedDomainEvent(_order, "default", "psp_1", 40m, "EUR", Now));
    }

    [Fact]
    public async Task A_lower_amount_is_refused_before_any_capture_where_the_channel_takes_only_the_whole()
    {
        PaymentIntent intent = Authorised();
        _provider.PartialCapture = false;

        Result result = await CaptureAsync(40m, "EUR");

        result.Error.ShouldBe(CaptureErrors.PartialUnsupported);
        _provider.Captures.ShouldBeEmpty();
        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_dispatch_after_an_amendment_takes_the_whole_hold_and_refunds_the_rest_where_no_part_is_taken()
    {
        // ADR-322: the record's total moved below what the channel holds, and the channel captures only the whole.
        PaymentIntent intent = Authorised();
        _orders.Record = _orders.Record! with { TotalAmount = 39.60m, Revision = 2 };
        _provider.PartialCapture = false;

        (await CaptureAsync()).Value.ShouldBe(new CaptureOutcome("default", CaptureOutcome.Captured));

        _provider.Captures.ShouldHaveSingleItem().Amount.ShouldBe(42.10m);
        intent.CapturedAmount.ShouldBe(42.10m);
        Stated(intent).ShouldBe(2.50m);
        Guid id = RefundRequest.AmendmentRefundId(intent.RefundIdKey, 2);
        _provider.Refunds.ShouldHaveSingleItem()
            .ShouldBe(new RefundRequest(id, "psp_1", 2.50m, "EUR", DeclineReasons.OrderAmended));
        Refund refund = _refunds.Added.ShouldHaveSingleItem();
        refund.Status.ShouldBe(RefundStatus.Succeeded);
        refund.DomainEvents.ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundedDomainEvent(_order, refund.Id, "default", "psp_1", 2.50m, "EUR", Now));
        Refund.Refundable(intent, _refunds.Added).ShouldBe(39.60m, "what the capture keeps is the amended total");
    }

    [Fact]
    public async Task A_return_the_provider_only_accepts_is_stated_with_the_capture()
    {
        PaymentIntent intent = Authorised();
        _orders.Record = _orders.Record! with { TotalAmount = 39.60m, Revision = 1 };
        _provider.PartialCapture = false;
        _provider.RefundAnswer = new RefundResult.Accepted();

        (await CaptureAsync()).IsSuccess.ShouldBeTrue();

        Stated(intent).ShouldBe(2.50m);
        _refunds.Added.ShouldHaveSingleItem().Status.ShouldBe(RefundStatus.Accepted);
        intent.NextCheckAt.ShouldNotBeNull("nobody else asks what became of it");
    }

    [Fact]
    public async Task A_return_the_provider_declines_is_not_stated_with_the_capture()
    {
        PaymentIntent intent = Authorised();
        _orders.Record = _orders.Record! with { TotalAmount = 39.60m, Revision = 1 };
        _provider.PartialCapture = false;
        _provider.RefundAnswer = new RefundResult.Declined("refund_window_closed");

        (await CaptureAsync()).IsSuccess.ShouldBeTrue();

        intent.CapturedAmount.ShouldBe(42.10m);
        Stated(intent).ShouldBe(0m, "a receipt would wait for money that is not coming back");
        _refunds.Added.ShouldHaveSingleItem().Status.ShouldBe(RefundStatus.Failed);
    }

    [Fact]
    public async Task An_amendment_on_a_channel_that_refunds_no_part_keeps_the_whole_and_refunds_nothing()
    {
        PaymentIntent intent = Authorised();
        _orders.Record = _orders.Record! with { TotalAmount = 39.60m, Revision = 1 };
        _provider.PartialCapture = false;
        _provider.PartialRefund = false;

        (await CaptureAsync()).IsSuccess.ShouldBeTrue();

        intent.CapturedAmount.ShouldBe(42.10m);
        Stated(intent).ShouldBe(0m);
        _provider.Refunds.ShouldBeEmpty();
        _refunds.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_whole_hold_capture_does_not_replay_a_refund_another_order_holds_under_the_amendments_id()
    {
        PaymentIntent intent = Authorised();
        _orders.Record = _orders.Record! with { TotalAmount = 39.60m, Revision = 1 };
        _provider.PartialCapture = false;
        _refunds.Seed(
            Refund.Requested(
                new RefundId(RefundRequest.AmendmentRefundId(intent.RefundIdKey, 1)),
                PaymentIntentId.First(OrderId.New()),
                "psp_9",
                1m,
                "EUR",
                "goodwill",
                Now));

        (await CaptureAsync()).IsSuccess.ShouldBeTrue();

        intent.CapturedAmount.ShouldBe(42.10m);
        _provider.Refunds.ShouldBeEmpty();
        _refunds.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_dispatch_after_an_amendment_captures_the_amended_total_where_the_channel_takes_part()
    {
        PaymentIntent intent = Authorised();
        _orders.Record = _orders.Record! with { TotalAmount = 39.60m, Revision = 1 };

        (await CaptureAsync()).IsSuccess.ShouldBeTrue();

        _provider.Captures.ShouldHaveSingleItem().Amount.ShouldBe(39.60m);
        intent.CapturedAmount.ShouldBe(39.60m);
        _provider.Refunds.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_whole_amount_is_captured_on_a_channel_that_takes_only_the_whole()
    {
        Authorised();
        _provider.PartialCapture = false;

        (await CaptureAsync(42.10m, "EUR")).IsSuccess.ShouldBeTrue();

        _provider.Captures.ShouldHaveSingleItem().Amount.ShouldBe(42.10m);
    }

    [Fact]
    public async Task More_than_was_authorised_is_refused_with_no_call()
    {
        PaymentIntent intent = Authorised();

        Result result = await CaptureAsync(42.11m, "EUR");

        result.Error.ShouldBe(CaptureErrors.AboveAuthorised);
        _provider.Captures.ShouldBeEmpty();
        _provider.CapabilityReads.ShouldBe(0);
        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
    }

    [Fact]
    public async Task Another_currency_is_refused_with_no_call()
    {
        Authorised();

        Result result = await CaptureAsync(40m, "USD");

        result.Error.ShouldBe(CaptureErrors.CurrencyMismatch);
        _provider.Captures.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_second_trigger_finds_the_intent_captured_and_changes_nothing()
    {
        PaymentIntent intent = Authorised();
        await CaptureAsync();
        intent.ClearDomainEvents();

        (await CaptureAsync(40m, "EUR")).Value.Outcome.ShouldBe(CaptureOutcome.Unchanged);

        _provider.Captures.Count.ShouldBe(1);
        intent.CapturedAmount.ShouldBe(42.10m);
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_decline_is_kept_and_raised_once_and_the_intent_stays_authorised()
    {
        PaymentIntent intent = Authorised();
        _provider.CaptureAnswer = new CaptureResult.Declined("capture_expired");

        (await CaptureAsync()).Value.ShouldBe(
            new CaptureOutcome("default", CaptureOutcome.Declined),
            "the trigger was served; the failure is the event's to say");

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
        intent.CaptureFailedAt.ShouldBe(Now);
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentCaptureFailedDomainEvent(_order, "capture_expired", Now));
    }

    [Fact]
    public async Task A_trigger_after_a_recorded_failure_asks_nobody_again()
    {
        PaymentIntent intent = Authorised();
        _provider.CaptureAnswer = new CaptureResult.Declined("capture_expired");
        await CaptureAsync();
        intent.ClearDomainEvents();

        (await CaptureAsync(40m, "EUR")).Value.Outcome.ShouldBe(CaptureOutcome.Unchanged);

        _provider.Captures.Count.ShouldBe(1, "the key would replay the refusal");
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_authorisation_its_orders_cancellation_voided_is_reported_failed_with_no_call()
    {
        PaymentIntent intent = Authorised();
        _orders.Record = _orders.Record! with { CancelledAt = Now.AddMinutes(-1) };

        (await CaptureAsync()).Value.ShouldBe(new CaptureOutcome("default", CaptureOutcome.Voided));

        _provider.Captures.ShouldBeEmpty("the cancellation released what a capture would take");
        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
        intent.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBe(new PaymentCaptureFailedDomainEvent(_order, CaptureErrors.AuthorisationVoided, Now));
    }

    [Fact]
    public async Task An_order_with_no_payment_has_nothing_to_capture()
    {
        Result result = await CaptureAsync();

        result.Error.ShouldBe(CaptureErrors.NoAuthorisation);
        _provider.Captures.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_payment_with_no_authorisation_has_nothing_to_capture()
    {
        PaymentIntent pending = PaymentIntent.Open(PaymentIntentId.First(_order), 42.10m, "EUR", "default", Now);
        _intents.Seed(pending);

        Result result = await CaptureAsync();

        result.Error.ShouldBe(CaptureErrors.NoAuthorisation);
        result.Error.Type.ShouldBe(ErrorType.Rule, "a refusal is acknowledged and counted, never retried (§9.8)");
        _provider.Captures.ShouldBeEmpty();
        pending.Status.ShouldBe(PaymentIntentStatus.Pending);
    }

    [Fact]
    public async Task A_provider_that_cannot_answer_throws_and_records_nothing()
    {
        PaymentIntent intent = Authorised();
        _provider.CaptureFault = new PaymentProviderUnavailableException("down");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => CaptureAsync());

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised, "a fault is not a decline: the bus delivers it again");
        intent.CaptureFailedAt.ShouldBeNull();
        intent.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_record_with_no_total_captures_what_the_intent_holds()
    {
        Authorised();
        _orders.Record = null;

        (await CaptureAsync()).IsSuccess.ShouldBeTrue();

        _provider.Captures.ShouldHaveSingleItem().Amount.ShouldBe(42.10m);
    }

    [Fact]
    public async Task A_dispatch_takes_nothing_that_is_due_on_delivery_and_an_amount_asked_for_is_refused()
    {
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(_order), 42.10m, "EUR", "cash", Now.AddMinutes(-30));
        intent.ConfirmOnDelivery("ord_1", Now).ShouldBeTrue();
        intent.ClearDomainEvents();
        _intents.Seed(intent);

        (await CaptureAsync()).Value.Outcome.ShouldBe(CaptureOutcome.Unchanged);
        Result asked = await CaptureAsync(40m, "EUR");

        asked.Error.ShouldBe(CaptureErrors.CollectedOnDelivery);
        asked.Error.Type.ShouldBe(ErrorType.Rule, "a refusal is acknowledged and counted, never retried (§9.8)");
        _provider.Captures.ShouldBeEmpty();
        intent.Status.ShouldBe(PaymentIntentStatus.OnDelivery);
        intent.DomainEvents.ShouldBeEmpty();
    }
}
