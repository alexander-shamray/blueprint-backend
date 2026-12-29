using Common.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Payments.Application.Intents;
using Payments.Application.Intents.ApplyStartResult;
using Payments.Application.Intents.EndAttempt;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Application.Reconciliation.ApplyProviderStatus;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>The end of an attempt by what the attempt is, through the units it dispatches: *ended* is said only once
/// no money is held.</summary>
public class EndPaymentAttemptHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly OrderId _order = OrderId.New();
    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;
    private readonly RecordingRefunds _refunds;
    private readonly RecordingProvider _provider = new();
    private readonly OneChannel _channels;
    private readonly Units _units;

    public EndPaymentAttemptHandlerTests()
    {
        _intents = new RecordingIntents(_orders);
        _refunds = new RecordingRefunds(_orders);
        _channels = new OneChannel(_provider);
        _units = new Units(this);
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

    private Task<Result> EndAsync(int attempt = 1) =>
        new EndPaymentAttemptHandler(_units, _channels)
            .HandleAsync(new EndPaymentAttemptCommand(_order.Value, attempt), Ct);

    private PaymentIntent Pending(bool referenced = true)
    {
        PaymentIntent intent = PaymentIntent.Open(
            PaymentIntentId.First(_order),
            45m,
            "EUR",
            "second",
            Now.AddMinutes(-30));
        if (referenced)
        {
            PaymentAction action = new("redirect", "https://pay.invalid/a", Now.AddMinutes(5));
            intent.RequireAction("psp_1", action, Now.AddMinutes(-29)).ShouldBeTrue();
        }

        intent.ClearDomainEvents();
        _intents.Seed(intent);
        return intent;
    }

    private void Reads(string status, decimal amount = 45m) =>
        _provider.Payment = new ProviderPayment(
            "psp_1",
            status,
            amount,
            status == ProviderPayment.Captured ? amount : 0m,
            "EUR",
            []);

    private void ShouldHaveEnded(PaymentIntent intent)
    {
        intent.IsSettledAttempt.ShouldBeTrue();
        intent.DomainEvents.ShouldHaveSingleItem()
            .ShouldBe(new PaymentAttemptEndedDomainEvent(_order, intent.Id.Attempt, Now));
        _orders.Record!.EndedAttempt.ShouldBe(intent.Id.Attempt);
        _orders.Record.AttemptEndedAt.ShouldBe(Now);
    }

    private void ShouldNotHaveEnded(PaymentIntent intent)
    {
        _provider.Voids.ShouldBeEmpty();
        intent.DomainEvents.ShouldNotContain(e => e is PaymentAttemptEndedDomainEvent);
        _orders.Record!.EndedAttempt.ShouldBeNull();
    }

    [Fact]
    public async Task An_attempt_still_waiting_at_its_provider_is_voided_and_ended()
    {
        PaymentIntent intent = Pending();
        Reads(ProviderPayment.Pending);

        (await EndAsync()).IsSuccess.ShouldBeTrue();

        _provider.Gets.ShouldBe(["psp_1"]);
        _provider.Voids.ShouldHaveSingleItem().ShouldBe(new VoidRequest(_order.Value.ToString(), "psp_1"));
        _channels.Asked.ShouldAllBe(c => c == "second", "the attempt's channel, not the default of the moment");
        _units.Sent.ShouldBe(
        [
            nameof(SettleAttemptCommand),
            nameof(ApplyProviderStatusCommand),
            nameof(SettleAttemptCommand)
        ]);
        _intents.GetCallsBeforeLock.ShouldBe(0);
        ShouldHaveEnded(intent);
    }

    [Theory]
    [InlineData(ProviderPayment.Authorised, PaymentIntentStatus.Authorised)]
    [InlineData(ProviderPayment.Captured, PaymentIntentStatus.Captured)]
    public async Task An_attempt_its_provider_holds_paid_is_kept_and_confirms_the_order(
        string held,
        PaymentIntentStatus kept)
    {
        PaymentIntent intent = Pending();
        Reads(held);

        (await EndAsync()).IsSuccess.ShouldBeTrue();

        intent.Status.ShouldBe(kept);
        intent.DomainEvents.OfType<PaymentAuthorisedDomainEvent>().ShouldHaveSingleItem();
        ShouldNotHaveEnded(intent);
    }

    [Fact]
    public async Task An_attempt_its_provider_declined_is_declined_and_not_ended()
    {
        PaymentIntent intent = Pending();
        Reads(ProviderPayment.Declined);

        await EndAsync();

        intent.Status.ShouldBe(PaymentIntentStatus.Declined);
        intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentDeclinedDomainEvent>();
        ShouldNotHaveEnded(intent);
    }

    [Fact]
    public async Task A_void_that_was_made_and_not_recorded_is_ended_by_the_redelivery_and_not_declined()
    {
        // The process died between the void and the commit, so the provider reads what this service did to it.
        PaymentIntent intent = Pending();
        Reads(ProviderPayment.Voided);

        await EndAsync();

        _provider.Voids.ShouldBeEmpty("another may have voided it, and no protocol defines voiding it again");
        _units.Sent.ShouldNotContain(nameof(ApplyProviderStatusCommand), "applied, it would be a decline");
        ShouldHaveEnded(intent);
    }

    [Fact]
    public async Task A_payment_reported_after_it_was_read_as_voided_is_kept()
    {
        PaymentIntent intent = Pending();
        Reads(ProviderPayment.Voided);
        _units.Before(1, () => intent.Authorise("psp_1", Now).ShouldBeTrue());

        await EndAsync();

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
        ShouldNotHaveEnded(intent);
    }

    [Fact]
    public async Task An_authorisation_of_another_amount_is_released_and_the_attempt_ended()
    {
        PaymentIntent intent = Pending();
        Reads(ProviderPayment.Authorised, 44m);

        await EndAsync();

        _provider.Voids.ShouldHaveSingleItem();
        ShouldHaveEnded(intent);
    }

    [Fact]
    public async Task Another_amount_taken_is_for_a_person_since_no_void_returns_it()
    {
        PaymentIntent intent = Pending();
        Reads(ProviderPayment.Captured, 44m);

        await Should.ThrowAsync<PaymentMismatchException>(() => EndAsync());

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
        ShouldNotHaveEnded(intent);
    }

    [Fact]
    public async Task A_provider_that_cannot_be_read_leaves_the_attempt_as_it_was()
    {
        PaymentIntent intent = Pending();
        _provider.GetFault = new PaymentProviderUnavailableException("down");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => EndAsync());

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
        ShouldNotHaveEnded(intent);
    }

    [Fact]
    public async Task A_void_that_fails_records_nothing_and_the_redelivery_asks_again()
    {
        PaymentIntent intent = Pending();
        Reads(ProviderPayment.Pending);
        _provider.VoidFault = new PaymentProviderUnavailableException("taken meanwhile");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => EndAsync());

        intent.Status.ShouldBe(PaymentIntentStatus.Pending);
        ShouldNotHaveEnded(intent);

        // What made it fail: the customer paid between the read and the void.
        Reads(ProviderPayment.Authorised);
        _provider.VoidFault = null;
        await EndAsync();

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
        ShouldNotHaveEnded(intent);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_payment_reported_while_the_provider_is_asked_is_kept(int unit)
    {
        // Before the unit that applies the read, or before the one that would void.
        PaymentIntent intent = Pending();
        Reads(ProviderPayment.Pending);
        _units.Before(unit, () => intent.Authorise("psp_1", Now).ShouldBeTrue());

        await EndAsync();

        intent.Status.ShouldBe(PaymentIntentStatus.Authorised);
        ShouldNotHaveEnded(intent);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task An_order_cancelled_while_the_provider_is_asked_keeps_its_own_verdict(int unit)
    {
        PaymentIntent intent = Pending();
        Reads(ProviderPayment.Pending);
        _units.Before(
            unit,
            () =>
            {
                _orders.Record = _orders.Record! with { CancelledAt = Now };
                intent.Cancel(Now).ShouldBeTrue();
            });

        await EndAsync();

        intent.DeclineReason.ShouldBe(DeclineReasons.OrderCancelled);
        intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentDeclinedDomainEvent>();
        ShouldNotHaveEnded(intent);
    }

    [Fact]
    public async Task An_attempt_its_provider_is_still_starting_is_ended_and_answered_only_once_that_is_undone()
    {
        PaymentIntent intent = Pending(referenced: false);

        await EndAsync();

        _provider.Gets.ShouldBeEmpty();
        _provider.Voids.ShouldBeEmpty();
        intent.IsEndedAttempt.ShouldBeTrue();
        intent.IsSettledAttempt.ShouldBeFalse();
        intent.DomainEvents.ShouldBeEmpty();
        _orders.Record!.EndedAttempt.ShouldBe(1);
        _orders.Record.AttemptEndedAt.ShouldBe(Now);

        await new ApplyStartResultHandler(
                _orders,
                _intents,
                _refunds,
                _channels,
                new FixedClock(Now),
                NullLogger<ApplyStartResultHandler>.Instance)
            .HandleAsync(new ApplyStartResultCommand(intent.Id, new StartResult.Authorised("psp_1")), Ct);

        _provider.Voids.ShouldHaveSingleItem().Reference.ShouldBe("psp_1");
        ShouldHaveEnded(intent);
    }

    [Theory]
    [InlineData(PaymentIntentStatus.Authorised)]
    [InlineData(PaymentIntentStatus.Captured)]
    [InlineData(PaymentIntentStatus.OnDelivery)]
    [InlineData(PaymentIntentStatus.Declined)]
    public async Task An_attempt_that_has_its_verdict_is_left_alone(PaymentIntentStatus status)
    {
        PaymentIntent intent = Pending(referenced: false);
        _ = status switch
        {
            PaymentIntentStatus.Authorised => intent.Authorise("psp_1", Now),
            PaymentIntentStatus.Captured => intent.TakeInOneStep("psp_1", Now),
            PaymentIntentStatus.OnDelivery => intent.ConfirmOnDelivery("psp_1", Now),
            _ => intent.Decline("refused", Now)
        };
        intent.ClearDomainEvents();

        (await EndAsync()).IsSuccess.ShouldBeTrue();

        intent.Status.ShouldBe(status);
        intent.DomainEvents.ShouldBeEmpty();
        _provider.Gets.ShouldBeEmpty();
        ShouldNotHaveEnded(intent);
    }

    [Fact]
    public async Task An_attempt_never_opened_is_recorded_as_ended_at_what_it_would_have_asked_for()
    {
        await EndAsync();

        PaymentIntent never = _intents.Added.ShouldHaveSingleItem();
        never.Id.ShouldBe(PaymentIntentId.First(_order));
        never.Amount.ShouldBe(45m);
        never.Currency.ShouldBe("EUR");
        never.Channel.ShouldBe("default");
        _provider.Gets.ShouldBeEmpty();
        ShouldHaveEnded(never);
    }

    [Fact]
    public async Task An_attempt_never_opened_is_kept_under_the_channel_its_order_named()
    {
        _orders.Record = _orders.Record! with { Channel = "cash" };

        await EndAsync();

        _intents.Added.ShouldHaveSingleItem().Channel.ShouldBe("cash");
    }

    [Theory]
    [InlineData("no record")]
    [InlineData("not placed")]
    [InlineData("not re-priced")]
    public async Task The_end_of_an_attempt_whose_order_or_amount_is_unknown_waits(string missing)
    {
        _orders.Record = missing switch
        {
            "no record" => null,
            "not placed" => new PaymentOrderRecord(_order, null, 50m, "EUR", null, null, 56m) { Attempt = 2 },
            _ => _orders.Record
        };
        PaymentOrderRecord? before = _orders.Record;

        await Should.ThrowAsync<PaymentOrderNotYetKnownException>(() => EndAsync(attempt: 2));

        _intents.Added.ShouldBeEmpty();
        _orders.Record.ShouldBe(before);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("authorised")]
    [InlineData("missing")]
    [InlineData("ended and not said")]
    public async Task The_end_of_an_attempt_never_opened_waits_until_the_one_before_has_ended(string before)
    {
        if (before != "missing")
        {
            PaymentIntent first = Pending(referenced: before != "ended and not said");
            if (before == "authorised")
                first.Authorise("psp_1", Now).ShouldBeTrue();
            else if (before == "ended and not said")
                first.EndAttempt(Now, settled: false).ShouldBeTrue();
        }

        _orders.Record = _orders.Record! with { Attempt = 2, TotalAmount = 50m, AuthorisationAmount = 56m };

        await Should.ThrowAsync<PaymentOrderNotYetKnownException>(() => EndAsync(attempt: 2));

        _intents.Added.ShouldBeEmpty();
        _orders.Record.EndedAttempt.ShouldBeNull();
    }

    [Fact]
    public async Task The_end_of_an_attempt_never_opened_is_said_once_the_one_before_is_settled()
    {
        Pending().EndAttempt(Now, settled: true).ShouldBeTrue();
        _orders.Record = _orders.Record! with { Attempt = 2, TotalAmount = 50m, AuthorisationAmount = 56m };

        await EndAsync(attempt: 2);

        PaymentIntent never = _intents.Added.ShouldHaveSingleItem();
        never.Id.ShouldBe(PaymentIntentId.First(_order, 2));
        never.Amount.ShouldBe(56m);
        ShouldHaveEnded(never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_end_told_again_says_nothing_more(bool opened)
    {
        PaymentIntent? intent = opened ? Pending() : null;
        Reads(ProviderPayment.Pending);
        await EndAsync();
        intent ??= _intents.Added.ShouldHaveSingleItem();
        _units.Sent.Clear();

        await EndAsync();

        _units.Sent.ShouldBe([nameof(SettleAttemptCommand)]);
        _provider.Voids.Count.ShouldBe(opened ? 1 : 0);
        ShouldHaveEnded(intent);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task The_end_of_a_cancelled_orders_attempt_changes_nothing_and_waits_for_nothing(int attempt)
    {
        _orders.Record = _orders.Record! with { CancelledAt = Now };

        (await EndAsync(attempt)).IsSuccess.ShouldBeTrue();

        _intents.Added.ShouldBeEmpty();
        _orders.Record.EndedAttempt.ShouldBeNull();
    }

    /// <summary>Runs each unit over the fakes, with what another message committed just before one of them.</summary>
    private sealed class Units(EndPaymentAttemptHandlerTests test) : IDispatcher
    {
        private readonly Dictionary<int, Action> _before = [];

        public List<string> Sent { get; } = [];

        /// <param name="unit">Counted from zero.</param>
        /// <param name="committed">What the other message changed.</param>
        public void Before(int unit, Action committed) => _before[unit] = committed;

        public async Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default)
        {
            if (_before.TryGetValue(Sent.Count, out Action? committed))
                committed();

            Sent.Add(command.GetType().Name);
            FixedClock clock = new(Now);

            object answer = command switch
            {
                SettleAttemptCommand settle =>
                    await new SettleAttemptHandler(test._orders, test._intents, test._channels, clock)
                        .HandleAsync(settle, ct),
                ApplyProviderStatusCommand apply =>
                    await new ApplyProviderStatusHandler(
                            test._orders,
                            test._intents,
                            test._refunds,
                            clock,
                            NullLogger<ApplyProviderStatusHandler>.Instance)
                        .HandleAsync(apply, ct),
                _ => throw new NotSupportedException($"{command.GetType().Name} is not this handler's to send.")
            };

            return (TResult)answer;
        }

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default) =>
            throw new NotSupportedException("The handler asks no query.");
    }
}
