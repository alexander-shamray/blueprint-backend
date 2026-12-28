using Common.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Application.Refunds.RefundPayment;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Payments.Domain.Refunds.Events;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-258's refund command: one call under the order's lock, held to what is still refundable.</summary>
public class RefundPaymentHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;
    private readonly RecordingRefunds _refunds;
    private readonly RecordingProvider _provider = new();
    private readonly OrderId _order = OrderId.New();
    private readonly Guid _refund = Guid.CreateVersion7();

    public RefundPaymentHandlerTests()
    {
        _intents = new RecordingIntents(_orders);
        _refunds = new RecordingRefunds(_orders);
        _orders.Record = new PaymentOrderRecord(_order, Guid.CreateVersion7(), 42.10m, "EUR", Now.AddHours(-1), null);
    }

    private RefundPaymentHandler Handler() =>
        new(
            _orders,
            _intents,
            _refunds,
            new OneChannel(_provider),
            new FixedClock(Now),
            NullLogger<RefundPaymentHandler>.Instance);

    private Task<Result> RefundAsync(decimal amount, Guid? id = null, string currency = "EUR", Guid? order = null) =>
        Handler().HandleAsync(
            new RefundPaymentCommand(order ?? _order.Value, id ?? _refund, amount, currency, "goods_returned"),
            TestContext.Current.CancellationToken);

    private PaymentIntent Captured(decimal taken = 42.10m)
    {
        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(_order),
            42.10m,
            "EUR",
            "default",
            "psp_1",
            Now.AddHours(-1));
        intent.Capture(taken, Now.AddMinutes(-30)).ShouldBeTrue();
        intent.ClearDomainEvents();
        _intents.Seed(intent);
        return intent;
    }

    [Fact]
    public async Task A_full_refund_is_asked_once_under_the_callers_id_and_recorded_as_succeeded()
    {
        PaymentIntent intent = Captured();

        (await RefundAsync(42.10m)).IsSuccess.ShouldBeTrue();

        _provider.Refunds.ShouldHaveSingleItem()
            .ShouldBe(new RefundRequest(_refund, "psp_1", 42.10m, "EUR", "goods_returned"));
        _provider.CapabilityReads.ShouldBe(0, "a refund of everything taken asks no channel what it can do");

        Refund row = _refunds.Added.ShouldHaveSingleItem();
        row.RequestedBy.ShouldBeNull("the bus names nobody");
        row.Id.ShouldBe(new RefundId(_refund));
        row.Order.ShouldBe(_order);
        row.Kind.ShouldBe(RefundKind.Refund);
        row.Status.ShouldBe(RefundStatus.Succeeded);
        row.Reason.ShouldBe("goods_returned");
        row.DomainEvents.ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundedDomainEvent(_order, row.Id, "default", "psp_1", 42.10m, "EUR", Now));

        intent.Status.ShouldBe(PaymentIntentStatus.Captured, "ADR-258: fully refunded is no status of the intent");
        intent.NextCheckAt.ShouldBeNull();
    }

    [Fact]
    public async Task A_refund_the_provider_only_accepts_is_recorded_as_accepted_and_owes_a_check()
    {
        PaymentIntent intent = Captured();
        _provider.RefundAnswer = new RefundResult.Accepted();

        (await RefundAsync(42.10m)).IsSuccess.ShouldBeTrue();

        Refund row = _refunds.Added.ShouldHaveSingleItem();
        row.Status.ShouldBe(RefundStatus.Accepted);
        row.DomainEvents.ShouldBeEmpty("PaymentRefunded says money went back, and it has not yet");
        intent.NextCheckAt.ShouldBe(Now, "the reconciliation loop settles what no notification does");
    }

    [Fact]
    public async Task A_refund_the_provider_declines_is_recorded_as_failed_and_reported_once()
    {
        PaymentIntent intent = Captured();
        _provider.RefundAnswer = new RefundResult.Declined("refund_window_closed");

        (await RefundAsync(42.10m)).IsSuccess.ShouldBeTrue("the message is done: the failure is the record");

        Refund row = _refunds.Added.ShouldHaveSingleItem();
        row.Status.ShouldBe(RefundStatus.Failed);
        row.FailureReason.ShouldBe("refund_window_closed");
        row.DomainEvents.ShouldHaveSingleItem()
            .ShouldBe(new PaymentRefundFailedDomainEvent(_order, row.Id, "refund_window_closed", Now));
        intent.NextCheckAt.ShouldBeNull();
    }

    [Theory]
    [InlineData("succeeded")]
    [InlineData("accepted")]
    [InlineData("declined")]
    public async Task The_same_command_again_is_a_replay_that_asks_nobody(string first)
    {
        Captured();
        _provider.RefundAnswer = first switch
        {
            "accepted" => new RefundResult.Accepted(),
            "declined" => new RefundResult.Declined("refund_window_closed"),
            _ => new RefundResult.Succeeded()
        };
        (await RefundAsync(10m)).IsSuccess.ShouldBeTrue();
        _refunds.Added.Single().ClearDomainEvents();

        (await RefundAsync(10m)).IsSuccess.ShouldBeTrue();

        _provider.Refunds.Count.ShouldBe(1);
        _refunds.Added.Count.ShouldBe(1);
        _refunds.Added.Single().DomainEvents.ShouldBeEmpty("one event a refund, never two");
    }

    [Fact]
    public async Task The_same_id_for_other_money_is_refused_and_asks_nobody()
    {
        Captured();
        (await RefundAsync(10m)).IsSuccess.ShouldBeTrue();

        Result second = await RefundAsync(11m);

        second.Error.ShouldBe(RefundErrors.IdInUse);
        _provider.Refunds.Count.ShouldBe(1);
    }

    [Fact]
    public async Task The_same_id_for_other_lines_is_refused_and_for_the_same_in_another_order_is_a_replay()
    {
        Captured();
        RefundLine first = new(Guid.CreateVersion7(), 1m, 4m);
        RefundLine second = new(Guid.CreateVersion7(), 0.5m, 6m);
        (await RefundLinesAsync(first, second)).IsSuccess.ShouldBeTrue();
        _refunds.Added.ShouldHaveSingleItem().Lines.ShouldBe([first, second]);

        (await RefundLinesAsync(second, first)).IsSuccess.ShouldBeTrue();
        (await RefundLinesAsync(first)).Error.ShouldBe(RefundErrors.IdInUse);
        (await RefundLinesAsync(first, second with { Quantity = 1m })).Error.ShouldBe(RefundErrors.IdInUse);
        (await RefundAsync(10m)).Error.ShouldBe(RefundErrors.IdInUse, "by amount is another refund too");

        _provider.Refunds.Count.ShouldBe(1);
    }

    private Task<Result> RefundLinesAsync(params RefundLine[] lines) =>
        Handler().HandleAsync(
            new RefundPaymentCommand(_order.Value, _refund, 10m, "EUR", "goods_returned", lines),
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task An_id_another_order_or_a_void_holds_is_refused()
    {
        Captured();
        OrderId other = OrderId.New();
        _refunds.Seed(Refund.Requested(
            new RefundId(_refund),
            PaymentIntentId.First(other),
            "psp_9",
            10m,
            "EUR",
            "goodwill",
            Now));
        Guid voidId = Guid.CreateVersion7();
        _refunds.Seed(
            Refund.Voided(
                PaymentIntent.Authorised(
                    PaymentIntentId.First(new OrderId(voidId)),
                    10m,
                    "EUR",
                    "default",
                    "psp_8",
                    Now),
                Now));

        (await RefundAsync(10m)).Error.ShouldBe(RefundErrors.IdInUse);
        (await RefundAsync(10m, id: voidId)).Error.ShouldBe(RefundErrors.IdInUse);

        _provider.Refunds.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_id_this_service_reserves_for_a_payment_is_refused_and_asks_nobody()
    {
        Captured();
        OrderId other = OrderId.New();
        _intents.Seed(PaymentIntent.Authorised(
            PaymentIntentId.First(other),
            5m,
            "EUR",
            "default",
            "psp_2",
            Now.AddHours(-1)));

        Guid[] reserved =
        [
            _order.Value,
            RefundRequest.OneStepRefundId(_order.Value),
            RefundRequest.LateRefundId(_order.Value),
            RefundRequest.CancellationRefundId(_order.Value),
            other.Value,
            RefundRequest.CancellationRefundId(other.Value)
        ];

        foreach (Guid id in reserved)
            (await RefundAsync(10m, id: id)).Error.ShouldBe(RefundErrors.IdInUse);

        _provider.Refunds.ShouldBeEmpty();
        _refunds.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task Nothing_captured_is_nothing_to_refund()
    {
        (await RefundAsync(10m)).Error.ShouldBe(RefundErrors.NothingCaptured, "no intent");

        _intents.Seed(PaymentIntent.Authorised(PaymentIntentId.First(_order), 42.10m, "EUR", "default", "psp_1", Now));

        (await RefundAsync(10m)).Error.ShouldBe(RefundErrors.NothingCaptured, "held, not taken: a void returns it");
        _provider.Refunds.ShouldBeEmpty();
        _refunds.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task More_than_was_captured_is_refused_before_any_call()
    {
        Captured(taken: 40m);

        (await RefundAsync(40.01m)).Error.ShouldBe(RefundErrors.AboveRefundable);

        _provider.Refunds.ShouldBeEmpty();
        _provider.CapabilityReads.ShouldBe(0);
    }

    [Fact]
    public async Task Another_currency_than_the_payments_is_refused_before_any_call()
    {
        Captured();

        (await RefundAsync(10m, currency: "USD")).Error.ShouldBe(RefundErrors.CurrencyMismatch);

        _provider.Refunds.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_part_is_refused_on_a_channel_that_returns_only_the_whole()
    {
        Captured();
        _provider.PartialRefund = false;

        (await RefundAsync(10m)).Error.ShouldBe(RefundErrors.PartialUnsupported);
        _provider.Refunds.ShouldBeEmpty();

        (await RefundAsync(42.10m)).IsSuccess.ShouldBeTrue("the whole of what was taken is no part");
    }

    [Fact]
    public async Task Parts_are_made_until_nothing_is_left_and_one_more_is_refused()
    {
        Captured(taken: 40m);
        _provider.RefundAnswer = new RefundResult.Accepted();

        (await RefundAsync(15m, id: Guid.CreateVersion7())).IsSuccess.ShouldBeTrue();
        (await RefundAsync(25m, id: Guid.CreateVersion7())).IsSuccess.ShouldBeTrue();
        Result third = await RefundAsync(0.01m, id: Guid.CreateVersion7());

        third.Error.ShouldBe(RefundErrors.AboveRefundable, "an accepted refund is money on its way");
        _provider.Refunds.Select(r => r.Amount).ShouldBe([15m, 25m]);
    }

    [Fact]
    public async Task A_failed_refund_frees_its_amount_for_another_id()
    {
        Captured();
        _provider.RefundAnswer = new RefundResult.Declined("try_later");
        (await RefundAsync(42.10m)).IsSuccess.ShouldBeTrue();
        _provider.RefundAnswer = new RefundResult.Succeeded();

        (await RefundAsync(42.10m, id: Guid.CreateVersion7())).IsSuccess.ShouldBeTrue();

        _refunds.Added.Select(r => r.Status).ShouldBe([RefundStatus.Failed, RefundStatus.Succeeded]);
    }

    [Fact]
    public async Task The_amount_is_sent_and_kept_at_the_currencys_exponent()
    {
        Captured();

        (await RefundAsync(10.1000m)).IsSuccess.ShouldBeTrue();

        _provider.Refunds.Single().Amount.ToString(System.Globalization.CultureInfo.InvariantCulture).ShouldBe("10.10");
    }

    [Fact]
    public async Task The_orders_lock_is_taken_before_anything_is_read()
    {
        Captured();

        (await RefundAsync(10m)).IsSuccess.ShouldBeTrue();

        _orders.LockCalls.ShouldBe(1);
        _intents.GetCallsBeforeLock.ShouldBe(0);
        _refunds.ReadsBeforeLock.ShouldBe(0, "two refunds at once must each see what the other left");
    }

    [Fact]
    public async Task A_provider_that_cannot_be_reached_throws_and_records_no_refund()
    {
        Captured();
        _provider.RefundFault = new PaymentProviderUnavailableException("down");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => RefundAsync(10m));

        _refunds.Added.ShouldBeEmpty("a fault is no decline: the bus delivers the command again (ADR-247)");
    }

    [Fact]
    public async Task The_refund_goes_to_the_channel_the_payment_was_opened_on()
    {
        PaymentIntent intent = PaymentIntent.Authorised(
            PaymentIntentId.First(_order),
            42.10m,
            "EUR",
            "elsewhere",
            "psp_1",
            Now);
        intent.Capture(42.10m, Now).ShouldBeTrue();
        _intents.Seed(intent);
        OneChannel channels = new(_provider);
        RefundPaymentHandler handler = new(
            _orders,
            _intents,
            _refunds,
            channels,
            new FixedClock(Now),
            NullLogger<RefundPaymentHandler>.Instance);

        await handler.HandleAsync(
            new RefundPaymentCommand(_order.Value, _refund, 42.10m, "EUR", "goods_returned"),
            TestContext.Current.CancellationToken);

        channels.Asked.ShouldBe(["elsewhere"]);
    }

    [Fact]
    public async Task A_refund_a_person_makes_waits_for_its_report_and_owes_no_check()
    {
        PaymentIntent intent = Captured();
        _provider.RefundAnswer = new RefundResult.AwaitingReport();

        (await RefundAsync(42.10m)).IsSuccess.ShouldBeTrue();

        _refunds.Added.ShouldHaveSingleItem().Status.ShouldBe(RefundStatus.Accepted);
        intent.NextCheckAt.ShouldBeNull("ADR-271: the channel has nobody to ask");
    }
}
