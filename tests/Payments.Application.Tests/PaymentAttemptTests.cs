using Common.Application;
using Common.Contracts.Ordering.V2;
using Microsoft.Extensions.Logging.Abstractions;
using Payments.Application.Intents;
using Payments.Application.Intents.EndAttempt;
using Payments.Application.Intents.OpenPayment;
using Payments.Application.Intents.TakeCapture;
using Payments.Application.Orders;
using Payments.Application.Orders.RecordOrderAmended;
using Payments.Application.Orders.RecordOrderCancelled;
using Payments.Application.Orders.RecordOrderRepriced;
using Payments.Application.Provider;
using Payments.Application.Refunds.RefundPayment;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>Which attempt at its first payment an order is on, when the next one opens, and that each handler acts on
/// the live one (ADR-372).</summary>
public class PaymentAttemptTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly OrderId _order = OrderId.New();
    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;
    private readonly RecordingRefunds _refunds;
    private readonly RecordingProvider _provider = new();

    public PaymentAttemptTests()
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

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private OneChannel Channels => new(_provider);

    private PaymentIntentId Attempt(int number) => PaymentIntentId.First(_order, number);

    /// <summary>An attempt waiting on its customer, or still on its provider where it has no reference.</summary>
    private PaymentIntent Waiting(int number, decimal amount, bool referenced = true)
    {
        PaymentIntent intent = PaymentIntent.Open(Attempt(number), amount, "EUR", "default", Now.AddMinutes(-30));
        if (referenced)
        {
            PaymentAction action = new("redirect", "https://pay.invalid/a", Now.AddMinutes(5));
            intent.RequireAction($"psp_a{number}", action, Now.AddMinutes(-29)).ShouldBeTrue();
        }

        intent.ClearDomainEvents();
        _intents.Seed(intent);
        return intent;
    }

    /// <summary>Attempt 1 ended at 45, and settled unless its provider's answer is still to come.</summary>
    private PaymentIntent End(bool settled = true)
    {
        PaymentIntent ended = Waiting(1, 45m, referenced: settled);
        ended.EndAttempt(Now.AddMinutes(-20), settled).ShouldBeTrue();
        ended.ClearDomainEvents();
        _orders.Record = _orders.Record! with { EndedAttempt = 1, AttemptEndedAt = Now.AddMinutes(-20) };
        return ended;
    }

    private void Reprice() =>
        _orders.Record = _orders.Record! with { Attempt = 2, TotalAmount = 50m, AuthorisationAmount = 56m };

    /// <summary>Attempt 1 ended, and attempt 2 authorised at 56 of a total of 50.</summary>
    private PaymentIntent SecondAuthorised()
    {
        End();
        Reprice();
        PaymentIntent live = Waiting(2, 56m);
        live.Authorise("psp_a2", Now.AddMinutes(-10)).ShouldBeTrue();
        live.ClearDomainEvents();
        return live;
    }

    // Its channel holds, so the margin above the total is asked for (ADR-315).
    private Task<Result<OpenedPayment>> OpenAsync(int attempt, decimal amount) =>
        new OpenPaymentHandler(_orders, _intents, Channels, new FixedClock(Now)).HandleAsync(
            new OpenPaymentCommand(Attempt(attempt), amount, "EUR", new ChannelHold("default", true)),
            Ct);

    private async Task WaitsAsync(int attempt, decimal amount)
    {
        await Should.ThrowAsync<PaymentOrderNotYetKnownException>(() => OpenAsync(attempt, amount));
        _intents.Added.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(45)]
    [InlineData(40)]
    public async Task A_late_command_for_an_ended_attempt_opens_nothing_and_faults_nothing(int opened)
    {
        // A channel that does not hold had the attempt opened for the total, 40, which the record no longer has.
        PaymentIntent ended = Waiting(1, opened);
        ended.EndAttempt(Now.AddMinutes(-20), settled: true).ShouldBeTrue();
        _orders.Record = _orders.Record! with { EndedAttempt = 1, AttemptEndedAt = Now.AddMinutes(-20) };
        Reprice();

        (await OpenAsync(1, 45m)).Value.ShouldBe(new OpenedPayment("default", null, false));

        _intents.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_command_that_its_attempts_end_overtook_opens_nothing()
    {
        _intents.Seed(PaymentIntent.NeverOpened(Attempt(1), 45m, "EUR", "default", Now));
        _orders.Record = _orders.Record! with { EndedAttempt = 1, AttemptEndedAt = Now };

        (await OpenAsync(1, 45m)).Value.Start.ShouldBeNull();
    }

    [Fact]
    public async Task An_attempt_ended_before_its_providers_answer_is_started_again_to_be_undone()
    {
        End(settled: false);

        OpenedPayment opened = (await OpenAsync(1, 45m)).Value;

        opened.Start.ShouldNotBeNull().IdempotencyKey.ShouldBe($"start:{_order.Value}");
        opened.Cancelled.ShouldBeTrue();
        opened.EndIsDue.ShouldBeTrue("it ended twenty minutes ago, so no Start is in flight");
        _intents.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_next_attempt_waits_for_its_new_amount()
    {
        End();

        await WaitsAsync(2, 56m);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("declined")]
    [InlineData("missing")]
    public async Task The_next_attempt_waits_until_the_one_before_has_ended(string before)
    {
        if (before != "missing")
        {
            PaymentIntent first = Waiting(1, 45m);
            if (before == "declined")
                first.Decline("refused", Now).ShouldBeTrue();
        }

        Reprice();

        await WaitsAsync(2, 56m);
    }

    [Fact]
    public async Task The_next_attempt_waits_until_the_ended_one_is_known_to_hold_nothing()
    {
        PaymentIntent ended = End(settled: false);
        Reprice();

        await WaitsAsync(2, 56m);

        ended.SettleEndedAttempt(Now).ShouldBeTrue();
        (await OpenAsync(2, 56m)).Value.Start.ShouldNotBeNull();
        ended.NextCheckAt.ShouldNotBeNull("the next opens at once, and not when the checks of this one end");
    }

    [Fact]
    public async Task The_next_attempt_is_opened_at_the_new_amount_under_a_key_of_its_own()
    {
        End();
        Reprice();

        StartRequest start = (await OpenAsync(2, 56m)).Value.Start.ShouldNotBeNull();

        start.IdempotencyKey.ShouldBe($"start:{_order.Value}-a2");
        start.Amount.ShouldBe(56m);
        PaymentIntent opened = _intents.Added.ShouldHaveSingleItem();
        opened.Id.ShouldBe(Attempt(2));
        opened.Status.ShouldBe(PaymentIntentStatus.Pending);
    }

    [Fact]
    public async Task The_next_attempt_at_the_old_amount_is_a_fault()
    {
        End();
        Reprice();

        await Should.ThrowAsync<PaymentMismatchException>(() => OpenAsync(2, 45m));

        _intents.Added.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_next_attempt_of_a_cancelled_order_is_declined_whatever_it_would_have_waited_for(bool ready)
    {
        if (ready)
        {
            End();
            Reprice();
        }

        _orders.Record = _orders.Record! with { CancelledAt = Now };

        (await OpenAsync(2, 56m)).Value.Start.ShouldBeNull();

        PaymentIntent declined = _intents.Added.ShouldHaveSingleItem();
        declined.Id.ShouldBe(Attempt(2));
        declined.Status.ShouldBe(PaymentIntentStatus.Declined);
        declined.DeclineReason.ShouldBe(DeclineReasons.OrderCancelled);
    }

    [Fact]
    public async Task An_end_sent_out_of_turn_never_leaves_two_attempts_live()
    {
        PaymentIntent first = Waiting(1, 45m);

        await RepriceAsync(2, 56m);
        await Should.ThrowAsync<PaymentOrderNotYetKnownException>(() => EndAsync(2));
        await RepriceAsync(3, 67m);
        await WaitsAsync(3, 67m);

        first.Status.ShouldBe(PaymentIntentStatus.Pending);
        _orders.Record!.EndedBecause(first.Id).ShouldBeNull("nobody ended attempt 1");

        // Each redelivery after attempt 1 is ended then goes through, and attempt 3 alone is live.
        await EndAsync(1);
        await EndAsync(2);
        (await OpenAsync(3, 67m)).Value.Start.ShouldNotBeNull();

        IReadOnlyList<PaymentIntent> payments = await _intents.ListAsync(_order, Ct);
        payments.Where(i => i.Status != PaymentIntentStatus.Cancelled)
            .ShouldHaveSingleItem()
            .Id.ShouldBe(Attempt(3));
    }

    private Task<Result> RepriceAsync(int attempt, decimal amount) =>
        new RecordOrderRepricedHandler(_orders)
            .HandleAsync(new RecordOrderRepricedCommand(_order.Value, attempt, amount, amount, "EUR"), Ct);

    private Task<Result<AttemptStep>> EndAsync(int attempt) =>
        new SettleAttemptHandler(_orders, _intents, Channels, new FixedClock(Now))
            .HandleAsync(new SettleAttemptCommand(Attempt(attempt), AttemptReading.Unpaid), Ct);

    [Fact]
    public async Task An_attempt_asked_for_again_while_its_customer_pays_is_left_alone()
    {
        Waiting(1, 45m);

        (await OpenAsync(1, 45m)).Value.ShouldBe(new OpenedPayment("default", null, false));

        _intents.Added.ShouldBeEmpty();
    }

    private Task<Result<CaptureOutcome>> CaptureAsync() =>
        new TakeCaptureHandler(
                _orders,
                _intents,
                _refunds,
                Channels,
                new FixedClock(Now),
                NullLogger<TakeCaptureHandler>.Instance)
            .HandleAsync(new TakeCaptureCommand(Attempt(1), null, null), Ct);

    [Fact]
    public async Task A_despatch_captures_the_live_attempt()
    {
        PaymentIntent live = SecondAuthorised();

        (await CaptureAsync()).Value.Outcome.ShouldBe(CaptureOutcome.Captured);

        CaptureRequest capture = _provider.Captures.ShouldHaveSingleItem();
        capture.IdempotencyKey.ShouldBe($"capture:{_order.Value}-a2");
        capture.Reference.ShouldBe("psp_a2");
        capture.Amount.ShouldBe(50m);
        live.CapturedAmount.ShouldBe(50m);
    }

    [Fact]
    public async Task A_despatch_told_again_returns_once_what_the_live_attempt_took_above_an_amended_total()
    {
        // As a provider that captures only in full reports it, with the refund's own unit lost (ADR-403).
        SecondAuthorised().Capture(56m, Now).ShouldBeTrue();
        _orders.Record = _orders.Record! with { Revision = 1 };

        await CaptureAsync();
        await CaptureAsync();

        Refund back = _refunds.Added.ShouldHaveSingleItem();
        back.Payment.ShouldBe(Attempt(2));
        back.Amount.ShouldBe(6m);
    }

    [Fact]
    public async Task A_lower_total_is_returned_from_the_supplement_and_then_from_the_live_attempt()
    {
        PaymentIntent live = SecondAuthorised();
        live.Capture(45m, Now).ShouldBeTrue();
        PaymentIntentId second = new(_order, 1);
        await _orders.ApplySupplementAsync(second, 1, Ct);
        PaymentIntent supplement = PaymentIntent.Authorised(second, 5m, "EUR", "default", "psp_1", Now);
        supplement.Capture(5m, Now).ShouldBeTrue();
        _intents.Seed(supplement);
        RecordOrderAmendedHandler amender = new(
            _orders,
            _intents,
            _refunds,
            Channels,
            new FixedClock(Now),
            NullLogger<RecordOrderAmendedHandler>.Instance);
        RecordOrderAmendedCommand amended = new(_order.Value, 2, 43m, "EUR");

        AmendedReturn? next = (await amender.HandleAsync(amended, Ct)).Value;
        (await amender.HandleAsync(amended with { Next = next }, Ct)).Value.ShouldBeNull();

        _refunds.Added.Select(r => (r.Payment, r.Amount)).ShouldBe([(second, 5m), (Attempt(2), 2m)]);
    }

    [Fact]
    public async Task A_refund_that_names_no_sequence_is_of_the_live_attempt()
    {
        SecondAuthorised();
        await CaptureAsync();
        RefundPaymentCommand command = new(_order.Value, Guid.CreateVersion7(), 10m, "EUR", "goodwill");

        (await RefundAsync(command)).IsSuccess.ShouldBeTrue();
        (await RefundAsync(command)).IsSuccess.ShouldBeTrue("the same id again is a replay");

        _provider.Refunds.ShouldHaveSingleItem().Reference.ShouldBe("psp_a2");
        _refunds.Added.ShouldHaveSingleItem().Payment.ShouldBe(Attempt(2));
    }

    [Fact]
    public async Task A_refund_may_not_take_an_id_reserved_for_the_first_attempt()
    {
        SecondAuthorised();
        await CaptureAsync();
        Guid reserved = RefundRequest.LateRefundId(_order.Value);

        (await RefundAsync(new RefundPaymentCommand(_order.Value, reserved, 10m, "EUR", "goodwill")))
            .Error.ShouldBe(RefundErrors.IdInUse);

        _provider.Refunds.ShouldBeEmpty();
    }

    private Task<Result> RefundAsync(RefundPaymentCommand command) =>
        new RefundPaymentHandler(
                _orders,
                _intents,
                _refunds,
                Channels,
                new FixedClock(Now),
                NullLogger<RefundPaymentHandler>.Instance)
            .HandleAsync(command, Ct);

    [Fact]
    public async Task A_cancellation_releases_the_live_attempt_and_declines_the_order_once()
    {
        PaymentIntent ended = End();
        Reprice();
        PaymentIntent live = Waiting(2, 56m);
        RecordOrderCancelledHandler canceller =
            new(_orders, _intents, _refunds, Channels, new FixedClock(Now));

        await canceller.HandleAsync(new RecordOrderCancelledCommand(_order.Value, Now), Ct);
        await canceller.HandleAsync(new RecordOrderCancelledCommand(_order.Value, Now), Ct);

        _provider.Voids.ShouldHaveSingleItem().ShouldBe(new VoidRequest(Attempt(2).Key, "psp_a2"));
        live.Status.ShouldBe(PaymentIntentStatus.Cancelled);
        live.DeclineReason.ShouldBe(DeclineReasons.OrderCancelled);
        live.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentDeclinedDomainEvent>();
        ended.DomainEvents.ShouldBeEmpty();
        ended.DeclineReason.ShouldBe(DeclineReasons.Repriced);
    }

    private PaymentOrderRecord Record() => new(_order, null, 42.10m, "EUR", Now, null);

    [Fact]
    public void The_first_payment_is_the_current_attempts_and_a_supplement_is_itself()
    {
        PaymentOrderRecord record = Record() with { Attempt = 3 };
        PaymentIntentId supplement = new(_order, 2);

        record.Current(PaymentIntentId.First(_order)).ShouldBe(PaymentIntentId.First(_order, 3));
        record.Current(supplement).ShouldBe(supplement);
    }

    [Fact]
    public void An_ended_attempt_ends_itself_and_no_later_one_or_supplement()
    {
        PaymentOrderRecord record = Record() with { EndedAttempt = 1, AttemptEndedAt = Now };

        record.EndedBecause(PaymentIntentId.First(_order)).ShouldBe(DeclineReasons.Repriced);
        record.EndedBecause(PaymentIntentId.First(_order, 2)).ShouldBeNull();
        record.EndedBecause(new PaymentIntentId(_order, 1)).ShouldBeNull();
    }

    [Fact]
    public void A_cancellation_is_the_reason_for_every_payment()
    {
        PaymentOrderRecord record = Record() with { EndedAttempt = 1, AttemptEndedAt = Now, CancelledAt = Now };

        record.EndedBecause(PaymentIntentId.First(_order)).ShouldBe(DeclineReasons.OrderCancelled);
        record.EndedBecause(PaymentIntentId.First(_order, 2)).ShouldBe(DeclineReasons.OrderCancelled);
        record.EndedBecause(new PaymentIntentId(_order, 1)).ShouldBe(DeclineReasons.OrderCancelled);
    }

    [Fact]
    public async Task A_repriced_order_reaches_the_store_under_its_lock()
    {
        LockingOrderStore orders = new() { Record = Record() };
        OrderRepricedHandler handler = new(new Dispatcher(new RecordOrderRepricedHandler(orders)));

        await handler.HandleAsync(
            new OrderRepriced
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = _order.Value,
                OccurredAt = Now,
                OrderId = _order.Value,
                Attempt = 2,
                TotalAmount = 50m,
                AuthorisationAmount = 56m,
                SubtotalAmount = 45m,
                DiscountAmount = 1m,
                ChargesAmount = 6m,
                TaxAmount = 8m,
                Currency = "EUR",
                PriceHeldUntil = Now.AddHours(1),
                Lines = [new RepricedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), 45m, 1m, 8m)]
            },
            TestContext.Current.CancellationToken);

        orders.Repriced.ShouldHaveSingleItem().ShouldBe((2, 50m, 56m, "EUR", 1));
    }

    private sealed class Dispatcher(RecordOrderRepricedHandler handler) : IDispatcher
    {
        public async Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct) =>
            (TResult)(object)await handler.HandleAsync((RecordOrderRepricedCommand)(object)command, ct);

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
