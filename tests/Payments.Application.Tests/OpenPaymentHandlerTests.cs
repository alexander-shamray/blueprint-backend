using Common.Application;
using Payments.Application.Intents;
using Payments.Application.Intents.OpenPayment;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>The first unit of an authorisation (ADR-235): what it commits and what it leaves to ask.</summary>
public class OpenPaymentHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Payer = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;
    private readonly RecordingProvider _provider = new();
    private readonly OneChannel _channels;

    public OpenPaymentHandlerTests()
    {
        _intents = new RecordingIntents(_orders);
        _channels = new OneChannel(_provider, "second", missing: "dropped", withdrawn: "retiring");
    }

    private Task<Result<OpenedPayment>> Open(
        OrderId order,
        decimal amount = 42.10m,
        string currency = "EUR",
        ChannelHold? hold = null) =>
        new OpenPaymentHandler(_orders, _intents, _channels, new FixedClock(Now)).HandleAsync(
            new OpenPaymentCommand(PaymentIntentId.First(order), amount, currency, hold),
            TestContext.Current.CancellationToken);

    // A total of 42.10 bound at 46.31, as a line weighed after checkout may be (ADR-315).
    private static PaymentOrderRecord WithMargin(OrderId id) => Placed(id) with { AuthorisationAmount = 46.31m };

    private static PaymentOrderRecord Placed(OrderId id, decimal total = 42.10m, DateTimeOffset? cancelledAt = null) =>
        new(id, Payer, total, "EUR", Now.AddMinutes(-1), cancelledAt);

    [Fact]
    public async Task A_new_order_gets_a_pending_intent_and_a_start_to_make()
    {
        OrderId order = OrderId.New();
        _orders.Record = Placed(order);

        Result<OpenedPayment> opened = await Open(order);

        opened.Value.ShouldBe(new OpenedPayment(
            "second",
            new StartRequest(PaymentIntentId.First(order).Key, order.Value, Payer, 42.10m, "EUR"),
            false));
        PaymentIntent intent = _intents.Added.ShouldHaveSingleItem();
        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
        intent.Channel.ShouldBe("second", "chosen once, and every later call for the payment goes there");
        intent.DomainEvents.ShouldBeEmpty("no verdict exists until the provider has answered");
    }

    [Fact]
    public async Task An_order_that_names_a_channel_is_opened_on_that_one()
    {
        OrderId order = OrderId.New();
        _orders.Record = Placed(order) with { Channel = "cash" };

        Result<OpenedPayment> opened = await Open(order);

        opened.Value.Channel.ShouldBe("cash");
        opened.Value.Start.ShouldNotBeNull();
        _intents.Added.ShouldHaveSingleItem().Channel.ShouldBe("cash");
    }

    [Fact]
    public async Task A_named_channel_is_the_one_asked_whether_it_holds()
    {
        OrderId order = OrderId.New();
        _orders.Record = WithMargin(order) with { Channel = "cash" };

        (await Open(order, 46.31m, hold: new ChannelHold("second", true)))
            .Value.ShouldBe(new OpenedPayment("cash", null, false, HoldUnknown: true));
        await Open(order, 46.31m, hold: new ChannelHold("cash", false));

        _intents.Added.ShouldHaveSingleItem().Amount.ShouldBe(42.10m);
    }

    [Theory]
    [InlineData("dropped", 42.10)]
    [InlineData("dropped", 46.31)]
    [InlineData("retiring", 42.10)]
    [InlineData("retiring", 46.31)]
    public async Task A_name_no_offered_channel_has_is_declined_with_nothing_to_start(string named, decimal authorised)
    {
        OrderId order = OrderId.New();
        _orders.Record = Placed(order) with { Channel = named, AuthorisationAmount = authorised };

        Result<OpenedPayment> opened = await Open(order, authorised);

        opened.Value.ShouldBe(new OpenedPayment(named, null, false), "nobody is asked whether it holds");
        PaymentIntent intent = _intents.Added.ShouldHaveSingleItem();
        intent.Status.ShouldBe(PaymentIntentStatus.Declined);
        intent.DeclineReason.ShouldBe(DeclineReasons.ChannelUnknown);
        intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentDeclinedDomainEvent>();

        (await Open(order, authorised)).Value.Start.ShouldBeNull("a redelivery finds it decided");
        _intents.Added.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_payment_already_open_on_a_channel_no_longer_offered_is_started_again()
    {
        OrderId order = OrderId.New();
        _orders.Record = Placed(order) with { Channel = "retiring" };
        _intents.Seed(
            PaymentIntent.Open(PaymentIntentId.First(order), 42.10m, "EUR", "retiring", Now.AddMinutes(-1)));

        Result<OpenedPayment> opened = await Open(order);

        opened.Value.Channel.ShouldBe("retiring");
        opened.Value.Start.ShouldNotBeNull("the payment was opened before the channel was withdrawn");
    }

    [Fact]
    public async Task A_cancelled_order_that_named_no_known_channel_is_declined_for_its_cancellation()
    {
        OrderId order = OrderId.New();
        _orders.Record = Placed(order, cancelledAt: Now) with { Channel = "dropped" };

        await Open(order);

        _intents.Added.ShouldHaveSingleItem().DeclineReason.ShouldBe(DeclineReasons.OrderCancelled);
    }

    [Fact]
    public async Task Opening_calls_no_provider()
    {
        OrderId order = OrderId.New();
        _orders.Record = Placed(order);

        await Open(order);

        _provider.Requests.ShouldBeEmpty("Start may wait on a person, and this unit holds the order's lock");
        _channels.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_placed_order_whose_payer_was_erased_is_started_under_the_empty_payer()
    {
        // ADR-092 anonymises the payer to the empty id and keeps the order; declining it would need a new reason,
        // a closed-vocabulary addition that ships to consumers first (§9.2). Pinned so a change is a decision.
        OrderId order = OrderId.New();
        _orders.Record = Placed(order) with { CustomerId = Guid.Empty };

        Result<OpenedPayment> opened = await Open(order);

        opened.Value.Start!.PayerId.ShouldBe(Guid.Empty);
    }

    [Fact]
    public async Task A_pending_intent_with_no_reference_is_started_again()
    {
        // The process died between the two units, and the redelivery is what finishes the payment.
        OrderId order = OrderId.New();
        _orders.Record = Placed(order);
        _intents.Seed(PaymentIntent.Open(PaymentIntentId.First(order), 42.10m, "EUR", "first", Now.AddMinutes(-1)));

        Result<OpenedPayment> opened = await Open(order);

        opened.Value.ShouldBe(
            new OpenedPayment(
                "first",
                new StartRequest(PaymentIntentId.First(order).Key, order.Value, Payer, 42.10m, "EUR"),
                false),
            "on the channel the intent was opened on, whatever the default has become");
        _intents.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_cancelled_intent_with_no_reference_is_started_again_so_it_can_be_undone()
    {
        // Whether the first attempt reached the provider is not known here; its key makes the repeat that payment.
        OrderId order = OrderId.New();
        _orders.Record = Placed(order, cancelledAt: Now);
        PaymentIntent cancelled = PaymentIntent.Open(
            PaymentIntentId.First(order),
            42.10m,
            "EUR",
            "second",
            Now.AddMinutes(-1));
        cancelled.Cancel(Now);
        _intents.Seed(cancelled);

        Result<OpenedPayment> opened = await Open(order);

        opened.Value.Start.ShouldNotBeNull();
        opened.Value.Cancelled.ShouldBeTrue("ADR-253: so a channel that can say what it holds is asked first");
    }

    [Fact]
    public async Task Money_left_unreturned_faults_every_delivery_and_starts_nothing()
    {
        // ADR-246: a retry of the delivery that held it must not acknowledge the money a person has to return.
        OrderId order = OrderId.New();
        _orders.Record = Placed(order);
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(order),
            42.10m,
            "EUR",
            "second",
            Now.AddMinutes(-1));
        intent.MarkUnreturned("psp_1");
        _intents.Seed(intent);

        PaymentMismatchException fault = await Should.ThrowAsync<PaymentMismatchException>(() => Open(order));

        fault.Message.ShouldContain("psp_1");
        _intents.Added.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("authorised")]
    [InlineData("declined")]
    [InlineData("awaiting")]
    [InlineData("cancelled-with-reference")]
    public async Task An_intent_that_has_its_answer_starts_nothing(string state)
    {
        OrderId order = OrderId.New();
        _orders.Record = Placed(order);
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(order),
            42.10m,
            "EUR",
            "second",
            Now.AddMinutes(-1));
        PaymentAction action = new(PaymentAction.Redirect, "https://pay.invalid/1", Now.AddMinutes(15));

        switch (state)
        {
            case "authorised":
                intent.Authorise("psp_1", Now);
                break;
            case "declined":
                intent.Decline("card_declined", Now);
                break;
            case "awaiting":
                intent.RequireAction("psp_1", action, Now);
                break;
            default:
                intent.RequireAction("psp_1", action, Now);
                intent.Cancel(Now);
                break;
        }

        intent.ClearDomainEvents();
        _intents.Seed(intent);

        Result<OpenedPayment> opened = await Open(order);

        opened.Value.Start.ShouldBeNull();
        _intents.Added.ShouldBeEmpty();
        intent.DomainEvents.ShouldBeEmpty(
            "the first verdict is already staged, and a second is not idempotent downstream");
    }

    [Fact]
    public async Task No_record_is_a_wait_and_opens_nothing()
    {
        _orders.Record = null;

        await Should.ThrowAsync<PaymentOrderNotYetKnownException>(() => Open(OrderId.New(), 1m));

        _intents.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_cancelled_order_is_declined_order_cancelled_with_nothing_to_start()
    {
        OrderId order = OrderId.New();
        _orders.Record = new PaymentOrderRecord(order, null, null, null, null, Now.AddMinutes(-2));

        Result<OpenedPayment> opened = await Open(order);

        opened.Value.Start.ShouldBeNull("ADR-049: a cancelled order is never charged");
        PaymentIntent intent = _intents.Added.ShouldHaveSingleItem();
        intent.Status.ShouldBe(PaymentIntentStatus.Declined);
        intent.DeclineReason.ShouldBe(DeclineReasons.OrderCancelled);
    }

    [Fact]
    public async Task A_placed_then_cancelled_order_is_declined_order_cancelled_too()
    {
        OrderId order = OrderId.New();
        _orders.Record = Placed(order, cancelledAt: Now.AddSeconds(-5));

        Result<OpenedPayment> opened = await Open(order);

        opened.Value.Start.ShouldBeNull();
        _intents.Added.ShouldHaveSingleItem().DeclineReason.ShouldBe(DeclineReasons.OrderCancelled);
    }

    [Fact]
    public async Task A_placed_then_cancelled_order_with_other_money_is_a_mismatch_not_a_decline()
    {
        OrderId order = OrderId.New();
        _orders.Record = Placed(order, cancelledAt: Now.AddSeconds(-5));

        await Should.ThrowAsync<PaymentMismatchException>(() => Open(order, 99.99m, "USD"));

        _intents.Added.ShouldBeEmpty(
            "no customer-facing decline is published for a command that disagrees with the order");
    }

    [Theory]
    [InlineData(42.11, "EUR")]
    [InlineData(42.10, "USD")]
    public async Task A_mismatch_is_a_fault_and_opens_nothing(decimal amount, string currency)
    {
        OrderId order = OrderId.New();
        _orders.Record = Placed(order);

        await Should.ThrowAsync<PaymentMismatchException>(() => Open(order, amount, currency));

        _intents.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_resend_with_other_money_is_a_mismatch_even_when_an_intent_exists()
    {
        OrderId order = OrderId.New();
        _orders.Record = Placed(order);
        _intents.Seed(PaymentIntent.Authorised(
            PaymentIntentId.First(order),
            42.10m,
            "EUR",
            "default",
            "psp_1",
            Now.AddMinutes(-1)));

        await Should.ThrowAsync<PaymentMismatchException>(() => Open(order, 99.99m));
    }

    [Fact]
    public async Task The_record_is_locked_before_anything_else_is_read()
    {
        _orders.Record = null;

        await Should.ThrowAsync<PaymentOrderNotYetKnownException>(() => Open(OrderId.New(), 1m));

        _orders.LockCalls.ShouldBe(1);
        _intents.GetCallsBeforeLock.ShouldBe(0);
    }

    [Fact]
    public async Task An_order_with_a_margin_opens_nothing_until_its_channel_says_whether_it_holds()
    {
        OrderId order = OrderId.New();
        _orders.Record = WithMargin(order);

        Result<OpenedPayment> opened = await Open(order, 46.31m);

        opened.Value.ShouldBe(new OpenedPayment("second", null, false, HoldUnknown: true));
        _intents.Added.ShouldBeEmpty();
        _channels.Asked.ShouldBeEmpty("the capabilities are read outside the unit, as Start is");
    }

    [Theory]
    [InlineData(true, 46.31)]
    [InlineData(false, 42.10)]
    public async Task A_channel_that_holds_is_asked_for_the_bound_and_one_that_does_not_for_the_total(
        bool holds,
        decimal asked)
    {
        OrderId order = OrderId.New();
        _orders.Record = WithMargin(order);

        Result<OpenedPayment> opened = await Open(order, 46.31m, hold: new ChannelHold("second", holds));

        opened.Value.ShouldBe(new OpenedPayment(
            "second",
            new StartRequest(PaymentIntentId.First(order).Key, order.Value, Payer, asked, "EUR"),
            false));
        _intents.Added.ShouldHaveSingleItem().Amount.ShouldBe(asked, "the intent holds what the provider is asked");
    }

    [Fact]
    public async Task A_hold_read_on_another_channel_than_the_default_is_asked_again()
    {
        OrderId order = OrderId.New();
        _orders.Record = WithMargin(order);

        Result<OpenedPayment> opened = await Open(order, 46.31m, hold: new ChannelHold("first", true));

        opened.Value.HoldUnknown.ShouldBeTrue();
        _intents.Added.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_placed_order_with_a_margin_is_authorised_for_its_bound_and_not_its_total()
    {
        OrderId order = OrderId.New();
        _orders.Record = WithMargin(order);

        await Should.ThrowAsync<PaymentMismatchException>(() => Open(order, 42.10m));

        _intents.Added.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(46.31)]
    [InlineData(42.10)]
    public async Task An_intent_holding_the_total_answers_the_sagas_bound_and_a_reconciliations_total(decimal amount)
    {
        // A channel that does not hold took the total; the saga's redelivery asks for the bound again.
        OrderId order = OrderId.New();
        _orders.Record = WithMargin(order);
        _intents.Seed(PaymentIntent.Open(PaymentIntentId.First(order), 42.10m, "EUR", "first", Now.AddMinutes(-1)));

        Result<OpenedPayment> opened = await Open(order, amount);

        opened.Value.Start.ShouldBe(
            new StartRequest(PaymentIntentId.First(order).Key, order.Value, Payer, 42.10m, "EUR"),
            "the repeat is the same payment, for what the intent holds");
    }
}
