using Payments.Application.Intents;
using Payments.Application.Orders;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-372: how a total is divided once a captured supplement has given part of itself back.</summary>
public sealed class PaymentSharesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    private readonly LockingOrderStore _orders = new();
    private readonly RecordingRefunds _refunds = new();
    private readonly OrderId _order = OrderId.New();
    private readonly PaymentIntent _first;
    private readonly PaymentIntent _supplement;

    public PaymentSharesTests()
    {
        _orders.Record = new PaymentOrderRecord(_order, Guid.CreateVersion7(), 60m, "EUR", Now, null);
        _first = Held(0, 40m);
        _supplement = Held(1, 20m);
        _supplement.Capture(20m, Now).ShouldBeTrue();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PaymentIntent Held(int sequence, decimal amount)
    {
        PaymentIntentId id = new(_order, sequence);
        if (sequence > 0)
            _orders.ApplySupplementAsync(id, 1, Ct);

        return PaymentIntent.Authorised(id, amount, "EUR", "default", $"psp_{sequence}", Now);
    }

    private Refund Returned(decimal amount, string reason)
    {
        Refund refund = Refund.Requested(RefundId.New(), _supplement.Id, "psp_1", amount, "EUR", reason, Now);
        _refunds.Seed(refund);
        return refund;
    }

    private Task<decimal> FirstOfAsync(decimal total) =>
        PaymentShares.OfAsync(_first, [_first, _supplement], _orders.Record!, total, _refunds, Ct);

    [Fact]
    public async Task What_an_amendment_returned_of_a_supplement_falls_to_the_first_payment()
    {
        Returned(10m, DeclineReasons.OrderAmended);

        (await FirstOfAsync(50m)).ShouldBe(40m, "the supplement keeps 10 of the 50");
    }

    [Fact]
    public async Task What_was_returned_raises_the_first_payment_no_further_than_its_hold()
    {
        Returned(10m, DeclineReasons.OrderAmended);

        (await FirstOfAsync(60m)).ShouldBe(40m, "a share of 50 would have the whole capture refused");
    }

    [Fact]
    public async Task An_ended_attempt_has_no_share_and_takes_none_from_the_live_one()
    {
        PaymentIntent ended = PaymentIntent.NeverOpened(_first.Id, 40m, "EUR", "default", Now);
        PaymentIntent live = PaymentIntent.Authorised(
            PaymentIntentId.First(_order, 2),
            45m,
            "EUR",
            "default",
            "psp_a2",
            Now);
        PaymentIntent[] payments = [live, ended, _supplement];
        _orders.Record = _orders.Record! with { Attempt = 2, EndedAttempt = 1, AttemptEndedAt = Now };

        (await PaymentShares.OfAsync(ended, payments, _orders.Record, 60m, _refunds, Ct)).ShouldBe(0m);
        (await PaymentShares.OfAsync(live, payments, _orders.Record, 60m, _refunds, Ct)).ShouldBe(40m);
    }

    [Fact]
    public async Task A_total_above_what_the_payments_hold_is_still_the_callers_to_refuse()
    {
        Returned(10m, DeclineReasons.OrderAmended);

        (await FirstOfAsync(65m)).ShouldBe(45m);
    }

    [Fact]
    public async Task A_refund_that_no_amendment_asked_for_is_not_taken_again_from_the_first_payment()
    {
        Returned(5m, "goodwill");

        (await FirstOfAsync(50m)).ShouldBe(30m);
    }

    [Fact]
    public async Task An_amendments_refund_that_failed_leaves_the_supplement_whole()
    {
        Returned(10m, DeclineReasons.OrderAmended).Fail("refused", Now).ShouldBeTrue();

        (await FirstOfAsync(50m)).ShouldBe(30m);
    }

    [Fact]
    public async Task A_later_supplement_takes_what_the_one_before_it_gave_back()
    {
        PaymentIntent later = Held(2, 15m);
        Returned(10m, DeclineReasons.OrderAmended);

        (await PaymentShares.OfAsync(later, [_first, _supplement, later], _orders.Record!, 22m, _refunds, Ct))
            .ShouldBe(12m);
    }
}
