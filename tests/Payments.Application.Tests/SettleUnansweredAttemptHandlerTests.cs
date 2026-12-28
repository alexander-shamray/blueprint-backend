using Common.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Payments.Application.Intents.ApplyStartResult;
using Payments.Application.Intents.EndAttempt;
using Payments.Application.Intents.OpenPayment;
using Payments.Application.Intents.RecordTakenAfterEnd;
using Payments.Application.Intents.StartPayment;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Application.Reconciliation.EndUnansweredChecks;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>An attempt ended with no answer to Start is said to have ended once no Start can still be in flight,
/// through the units the command dispatches.</summary>
public class SettleUnansweredAttemptHandlerTests
{
    private static readonly DateTimeOffset EndedAt = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly OrderId _order = OrderId.New();
    private readonly LockingOrderStore _orders = new();
    private readonly RecordingIntents _intents;
    private readonly RecordingProvider _provider = new() { ReadByKey = true };
    private readonly OneChannel _channels;
    private readonly Units _units;
    private readonly PaymentIntent _intent;

    public SettleUnansweredAttemptHandlerTests()
    {
        _intents = new RecordingIntents(_orders);
        _channels = new OneChannel(_provider);
        _units = new Units(this);
        _orders.Record = new PaymentOrderRecord(
            _order,
            Guid.CreateVersion7(),
            45m,
            "EUR",
            EndedAt.AddHours(-1),
            null);
        _intent = PaymentIntent.Open(PaymentIntentId.First(_order), 45m, "EUR", "default", EndedAt.AddSeconds(-1));
        _intents.Seed(_intent);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void End()
    {
        _intent.EndAttempt(EndedAt, settled: false).ShouldBeTrue();
        _orders.Record = _orders.Record! with { EndedAttempt = 1, AttemptEndedAt = EndedAt };
    }

    private async Task<string> StartAsync(double after)
    {
        _units.Now = EndedAt.AddSeconds(after);
        return (await new StartPaymentHandler(_units, _channels)
            .HandleAsync(new StartPaymentCommand(_intent.Id, 45m, "EUR"), Ct)).Value.Outcome;
    }

    [Theory]
    [InlineData(30, false)]
    [InlineData(59.9, false)]
    [InlineData(60, true)]
    [InlineData(61, true)]
    public async Task Nothing_held_is_the_end_only_once_no_start_can_be_in_flight(double after, bool said)
    {
        End();

        (await StartAsync(after)).ShouldBe(StartOutcomes.NothingHeld);

        _provider.Finds.ShouldHaveSingleItem();
        _provider.Requests.ShouldBeEmpty();
        _intent.IsSettledAttempt.ShouldBe(said);
        _intent.DomainEvents.ShouldBe(
            said ? [new PaymentAttemptEndedDomainEvent(_order, 1, EndedAt.AddSeconds(after))] : []);
    }

    [Fact]
    public async Task The_end_is_said_once_and_the_provider_still_asked_until_the_last_check()
    {
        End();
        await StartAsync(61);

        (await StartAsync(120)).ShouldBe(StartOutcomes.NothingHeld);

        _provider.Finds.Count.ShouldBe(2);
        _intent.DomainEvents.ShouldHaveSingleItem();
        _intent.EndSaidAt.ShouldBe(EndedAt.AddSeconds(61));

        await new EndUnansweredChecksHandler(_orders, _intents)
            .HandleAsync(new EndUnansweredChecksCommand(_intent.Id), Ct);
        (await StartAsync(180)).ShouldBe(StartOutcomes.Acknowledged);
        _provider.Finds.Count.ShouldBe(2);
    }

    [Fact]
    public async Task An_authorisation_that_turns_up_after_the_end_was_said_is_voided_and_leaves_the_next_attempt()
    {
        End();
        await StartAsync(61);
        PaymentIntent live = PaymentIntent.Authorised(
            PaymentIntentId.First(_order, 2),
            56m,
            "EUR",
            "default",
            "psp_a2",
            EndedAt.AddMinutes(2));
        live.ClearDomainEvents();
        _intents.Seed(live);
        _provider.Held = new ProviderPayment("psp_1", ProviderPayment.Authorised, 45m, 0m, "EUR", []);
        _provider.Answer = new StartResult.Authorised("psp_1");
        _provider.VoidFault = new PaymentProviderUnavailableException("down");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => StartAsync(3600));
        _intent.NextCheckAt.ShouldNotBeNull("a return that failed is asked for again");
        _provider.VoidFault = null;
        await StartAsync(3700);
        (await StartAsync(3800)).ShouldBe(StartOutcomes.Acknowledged);

        _provider.Voids.ShouldHaveSingleItem();
        _provider.Requests.ShouldAllBe(r => r.IdempotencyKey == $"start:{_order.Value}");
        _intent.Reference.ShouldBe("psp_1");
        _intent.NextCheckAt.ShouldBeNull();
        _intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentAttemptEndedDomainEvent>();
        live.Status.ShouldBe(PaymentIntentStatus.Authorised);
        live.DomainEvents.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Money_found_taken_is_owed_back_and_the_end_waits_for_its_return(bool alreadySaid)
    {
        End();
        if (alreadySaid)
            await StartAsync(61);
        _provider.Held = new ProviderPayment("psp_1", ProviderPayment.Captured, 45m, 45m, "EUR", []);

        (await StartAsync(120)).ShouldBe(StartOutcomes.TakenAfterEnd);
        (await StartAsync(130)).ShouldBe(StartOutcomes.Acknowledged);

        _provider.Requests.ShouldBeEmpty();
        _provider.Voids.ShouldBeEmpty();
        _intents.GetCallsBeforeLock.ShouldBe(0);
        _intent.Reference.ShouldBe("psp_1");
        _intent.OwesReturn.ShouldBeTrue();
        _intent.NextCheckAt.ShouldBe(EndedAt.AddSeconds(120));
        _intent.IsSettledAttempt.ShouldBe(alreadySaid);

        // A Start still in flight at the read is answered after it, and finds nothing left to undo.
        await _units.SendAsync(new ApplyStartResultCommand(_intent.Id, new StartResult.Authorised("psp_1")), Ct);
        _provider.Voids.ShouldBeEmpty();

        _intent.RecordReturnAfterCancellation(EndedAt.AddSeconds(140)).ShouldBeTrue();
        _intent.EndSaidAt.ShouldBe(EndedAt.AddSeconds(alreadySaid ? 61 : 140));
        _intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentAttemptEndedDomainEvent>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_payment_found_voided_is_recorded_and_the_end_said_once(bool alreadySaid)
    {
        End();
        if (alreadySaid)
            await StartAsync(61);
        _provider.Held = new ProviderPayment("psp_1", ProviderPayment.Voided, 45m, 0m, "EUR", []);

        await StartAsync(120);

        _provider.Requests.ShouldBeEmpty();
        _provider.Voids.ShouldBeEmpty();
        _intent.Reference.ShouldBe("psp_1");
        _intent.UndoneStart.ShouldBeNull("the view of a voided payment does not say that it was held");
        _intent.NextCheckAt.ShouldBeNull();
        _intent.EndSaidAt.ShouldBe(EndedAt.AddSeconds(alreadySaid ? 61 : 120));
        _intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentAttemptEndedDomainEvent>();
    }

    [Fact]
    public async Task A_provider_read_too_early_settles_nothing_however_late_its_unit_runs()
    {
        // The Start still in flight at the read may have landed since, so the read is what the wait is held against.
        End();
        _units.AfterOpening = () => _units.Now = EndedAt.AddSeconds(90);

        (await StartAsync(30)).ShouldBe(StartOutcomes.NothingHeld);

        _intent.DomainEvents.ShouldBeEmpty();
        _intent.IsSettledAttempt.ShouldBeFalse();
    }

    [Fact]
    public async Task The_start_in_flight_that_lands_after_the_read_is_undone_and_says_the_end_itself()
    {
        End();
        await StartAsync(5);
        _units.Now = EndedAt.AddSeconds(15);
        await _units.SendAsync(new ApplyStartResultCommand(_intent.Id, new StartResult.Authorised("psp_1")), Ct);

        (await StartAsync(61)).ShouldBe(StartOutcomes.Acknowledged);

        _provider.Voids.ShouldHaveSingleItem().Reference.ShouldBe("psp_1");
        _intent.DomainEvents.ShouldHaveSingleItem()
            .ShouldBe(new PaymentAttemptEndedDomainEvent(_order, 1, EndedAt.AddSeconds(15)));
    }

    [Fact]
    public async Task A_channel_that_cannot_be_asked_says_the_end_by_its_answer_to_start()
    {
        End();
        _provider.ReadByKey = false;
        _provider.Answer = new StartResult.Declined("declined");

        (await StartAsync(5)).ShouldBe(StartOutcomes.Started);
        (await StartAsync(61)).ShouldBe(StartOutcomes.NothingHeld);
        (await StartAsync(3600)).ShouldBe(StartOutcomes.NothingHeld);

        _provider.Requests.ShouldHaveSingleItem("no check opens a payment for an end already said");
        _intent.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<PaymentAttemptEndedDomainEvent>();
    }

    [Fact]
    public async Task A_payment_its_orders_cancellation_ended_is_never_settled()
    {
        _intent.Cancel(EndedAt).ShouldBeTrue();
        _intent.ClearDomainEvents();
        DateTimeOffset? owed = _intent.NextCheckAt;
        _orders.Record = _orders.Record! with { CancelledAt = EndedAt };

        await StartAsync(120);
        await SettleAsync(120);

        _units.Sent.ShouldNotContain(nameof(SettleUnansweredAttemptCommand));
        _intent.DomainEvents.ShouldBeEmpty();
        _intent.NextCheckAt.ShouldBe(owed.ShouldNotBeNull());
    }

    [Theory]
    [InlineData(30, false)]
    [InlineData(61, true)]
    public async Task The_unit_holds_to_the_wait_whoever_sends_it(double after, bool said)
    {
        End();

        await SettleAsync(after);
        await SettleAsync(after);

        _intent.DomainEvents.Count.ShouldBe(said ? 1 : 0);
        _intents.GetCallsBeforeLock.ShouldBe(0);
    }

    [Fact]
    public async Task A_reference_is_recorded_for_no_payment_but_an_ended_attempts()
    {
        _intent.Cancel(EndedAt).ShouldBeTrue();
        _orders.Record = _orders.Record! with { EndedAttempt = 1, AttemptEndedAt = EndedAt };

        await SettleAsync(120, "psp_1");

        _intent.Reference.ShouldBeNull();
    }

    private async Task SettleAsync(double after, string? voided = null) =>
        (await new SettleUnansweredAttemptHandler(_orders, _intents, new FixedClock(EndedAt.AddSeconds(after)))
            .HandleAsync(new SettleUnansweredAttemptCommand(_intent.Id, voided), Ct)).IsSuccess.ShouldBeTrue();

    /// <summary>Runs each unit over the fakes at the instant the test set.</summary>
    private sealed class Units(SettleUnansweredAttemptHandlerTests test) : IDispatcher
    {
        public DateTimeOffset Now { get; set; }

        /// <summary>What happens once the first unit has committed, before the provider is read.</summary>
        public Action? AfterOpening { get; set; }

        public List<string> Sent { get; } = [];

        public async Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default)
        {
            Sent.Add(command.GetType().Name);
            FixedClock clock = new(Now);

            object answer = command switch
            {
                OpenPaymentCommand open =>
                    await new OpenPaymentHandler(test._orders, test._intents, test._channels, clock)
                        .HandleAsync(open, ct),
                SettleUnansweredAttemptCommand settle =>
                    await new SettleUnansweredAttemptHandler(test._orders, test._intents, clock)
                        .HandleAsync(settle, ct),
                RecordTakenAfterEndCommand taken =>
                    await new RecordTakenAfterEndHandler(
                            test._orders,
                            test._intents,
                            clock,
                            NullLogger<RecordTakenAfterEndHandler>.Instance)
                        .HandleAsync(taken, ct),
                ApplyStartResultCommand apply =>
                    await new ApplyStartResultHandler(
                            test._orders,
                            test._intents,
                            new RecordingRefunds(),
                            test._channels,
                            clock,
                            NullLogger<ApplyStartResultHandler>.Instance)
                        .HandleAsync(apply, ct),
                _ => throw new NotSupportedException($"{command.GetType().Name} is not this handler's to send.")
            };

            if (command is OpenPaymentCommand)
                AfterOpening?.Invoke();

            return (TResult)answer;
        }

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default) =>
            throw new NotSupportedException("The handler asks no query.");
    }
}
