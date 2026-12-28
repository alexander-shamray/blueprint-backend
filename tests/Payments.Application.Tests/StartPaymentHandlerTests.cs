using Common.Application;
using Payments.Application.Intents.ApplyStartResult;
using Payments.Application.Intents.EndAttempt;
using Payments.Application.Intents.StartPayment;
using Payments.Application.Intents.OpenPayment;
using Payments.Application.Intents.RecordTakenAfterEnd;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-235's order of work: one unit, the provider with no unit open, a second unit.</summary>
public class StartPaymentHandlerTests
{
    private static readonly Guid Order = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Payer = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly StartRequest Start = new(
        PaymentIntentId.First(new OrderId(Order)).Key,
        Order,
        Payer,
        42.10m,
        "EUR");

    private static readonly ProviderPayment Captured =
        new("psp_1", ProviderPayment.Captured, 42.10m, 42.10m, "EUR", []);

    private readonly List<string> _steps = [];
    private readonly ScriptedDispatcher _dispatcher;
    private readonly RecordingProvider _provider = new();
    private readonly OneChannel _channels;

    public StartPaymentHandlerTests()
    {
        _dispatcher = new ScriptedDispatcher(_steps);
        _channels = new OneChannel(new SteppedProvider(_provider, _steps));
    }

    private Task<Result<StartedPayment>> Authorise(decimal amount = 42.10m) =>
        new StartPaymentHandler(_dispatcher, _channels).HandleAsync(
            new StartPaymentCommand(PaymentIntentId.First(new OrderId(Order)), amount, "EUR"),
            TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public async Task An_order_with_a_margin_is_opened_again_with_its_channels_answer_on_holding(
        bool holdBeforeCapture,
        bool partialCapture,
        bool holds)
    {
        // ADR-315: the first unit cannot read the provider, so it hands the question back and the second open
        // carries the answer; a channel that captures only in full could not take the total from a margin.
        _provider.HoldBeforeCapture = holdBeforeCapture;
        _provider.PartialCapture = partialCapture;
        _dispatcher.OpenedInTurn.Enqueue(Result.Success(new OpenedPayment("second", null, false, HoldUnknown: true)));
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, false));
        _provider.Answer = new StartResult.Authorised("psp_1");

        Result<StartedPayment> result = await Authorise(46.31m);

        result.Value.Outcome.ShouldBe(StartOutcomes.Started);
        _steps.ShouldBe(["open", "open", "start", "apply"]);
        _dispatcher.Sent.OfType<OpenPaymentCommand>().ShouldBe(
        [
            new OpenPaymentCommand(PaymentIntentId.First(new OrderId(Order)), 46.31m, "EUR"),
            new OpenPaymentCommand(
                PaymentIntentId.First(new OrderId(Order)),
                46.31m,
                "EUR",
                new ChannelHold("second", holds))
        ]);
        _provider.CapabilityReads.ShouldBe(1);
    }

    [Fact]
    public async Task A_default_that_moves_while_its_hold_is_read_faults_for_the_redelivery()
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", null, false, HoldUnknown: true));

        await Should.ThrowAsync<InvalidOperationException>(() => Authorise(46.31m));

        _steps.ShouldBe(["open", "open"], "nothing was opened, so nothing is started");
    }

    [Fact]
    public async Task The_provider_is_asked_between_the_two_units()
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, false));
        _provider.Answer = new StartResult.Authorised("psp_1");

        Result<StartedPayment> result = await Authorise();

        result.Value.Outcome.ShouldBe(StartOutcomes.Started);
        _steps.ShouldBe(["open", "start", "apply"]);
        _dispatcher.Sent.OfType<OpenPaymentCommand>()
            .ShouldHaveSingleItem()
            .ShouldBe(new OpenPaymentCommand(PaymentIntentId.First(new OrderId(Order)), 42.10m, "EUR"));
        _provider.Requests.ShouldHaveSingleItem().ShouldBe(Start);
        _channels.Asked.ShouldBe(["second"], "the channel the first unit named, not the default of the moment");
        _dispatcher.Sent.OfType<ApplyStartResultCommand>()
            .ShouldHaveSingleItem()
            .ShouldBe(new ApplyStartResultCommand(
                PaymentIntentId.First(new OrderId(Order)),
                new StartResult.Authorised("psp_1")));
    }

    [Fact]
    public async Task Nothing_to_start_asks_no_provider()
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", null, false));

        Result<StartedPayment> result = await Authorise();

        result.Value.Outcome.ShouldBe(StartOutcomes.Acknowledged);
        _steps.ShouldBe(["open"]);
        _provider.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_start_that_fails_leaves_the_intent_pending()
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, false));
        _provider.StartFault = new PaymentProviderUnavailableException("down");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => Authorise());

        _steps.ShouldBe(["open", "start"], "the fault leaves the handler, and the redelivery asks again");
    }

    [Fact]
    public async Task A_refused_first_unit_is_the_commands_refusal()
    {
        Error refused = Error.Rule("payments.refused", "Refused.");
        _dispatcher.Opened = Result.Failure<OpenedPayment>(refused);

        Result<StartedPayment> result = await Authorise();

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(refused);
        _steps.ShouldBe(["open"]);
    }

    [Fact]
    public async Task The_second_units_outcome_is_the_commands()
    {
        Error refused = Error.Rule("payments.refused", "Refused.");
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, false));
        _dispatcher.Applied = Result.Failure(refused);

        Result<StartedPayment> result = await Authorise();

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(refused);
    }

    [Fact]
    public async Task A_cancelled_payment_its_provider_holds_nothing_for_is_not_started()
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, true));
        _provider.ReadByKey = true;

        Result<StartedPayment> result = await Authorise();

        result.Value.Outcome.ShouldBe(StartOutcomes.NothingHeld);
        _steps.ShouldBe(["open", "find"], "ADR-253: nothing is opened for a cancelled order only to be undone");
        _provider.Finds.ShouldBe([$"start:{Order}"]);
        _channels.Asked.ShouldBe(["second"]);
    }

    [Fact]
    public async Task An_ended_attempt_its_provider_holds_nothing_for_has_its_end_settled()
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, true, EndIsDue: true));
        _provider.ReadByKey = true;

        (await Authorise()).Value.Outcome.ShouldBe(StartOutcomes.NothingHeld);

        _steps.ShouldBe(["open", "find", "settle"]);
        _dispatcher.Sent.OfType<SettleUnansweredAttemptCommand>()
            .ShouldHaveSingleItem()
            .ShouldBe(new SettleUnansweredAttemptCommand(PaymentIntentId.First(new OrderId(Order))));
    }

    [Fact]
    public async Task An_ended_attempt_its_provider_holds_is_undone_and_not_settled_as_unheld()
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, true, EndIsDue: true));
        _provider.ReadByKey = true;
        _provider.Held = new ProviderPayment("psp_1", ProviderPayment.Authorised, 42.10m, 0m, "EUR", []);

        (await Authorise()).Value.Outcome.ShouldBe(StartOutcomes.Started);

        _steps.ShouldBe(["open", "find", "start", "apply"]);
    }

    [Fact]
    public async Task An_ended_attempts_payment_found_voided_settles_its_end_and_is_not_voided_again()
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, true, EndIsDue: true));
        _provider.ReadByKey = true;
        _provider.Held = new ProviderPayment("psp_1", ProviderPayment.Voided, 42.10m, 0m, "EUR", []);

        (await Authorise()).Value.Outcome.ShouldBe(StartOutcomes.NothingHeld);

        _steps.ShouldBe(["open", "find", "settle"]);
        _dispatcher.Sent.OfType<SettleUnansweredAttemptCommand>()
            .ShouldHaveSingleItem()
            .ShouldBe(new SettleUnansweredAttemptCommand(PaymentIntentId.First(new OrderId(Order)), "psp_1"));
    }

    [Fact]
    public async Task A_cancelled_orders_payment_found_voided_is_started_again_as_before()
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, true));
        _provider.ReadByKey = true;
        _provider.Held = new ProviderPayment("psp_1", ProviderPayment.Voided, 42.10m, 0m, "EUR", []);

        (await Authorise()).Value.Outcome.ShouldBe(StartOutcomes.Started);

        _steps.ShouldBe(["open", "find", "start", "apply"]);
    }

    [Fact]
    public async Task A_said_end_is_not_started_again_on_a_channel_that_cannot_be_asked()
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, true, EndIsDue: true, EndSaid: true));

        (await Authorise()).Value.Outcome.ShouldBe(StartOutcomes.NothingHeld);

        _steps.ShouldBe(["open"], "each check would open a payment only to undo it");
    }

    [Fact]
    public async Task A_refused_settlement_is_the_commands_refusal()
    {
        Error refused = Error.Rule("payments.refused", "Refused.");
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, true, EndIsDue: true));
        _dispatcher.Settled = Result.Failure(refused);
        _provider.ReadByKey = true;

        (await Authorise()).Error.ShouldBe(refused);
    }

    [Fact]
    public async Task A_cancelled_payment_its_provider_holds_is_started_again_to_be_undone()
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, true));
        _provider.ReadByKey = true;
        _provider.Held = new ProviderPayment("psp_1", ProviderPayment.Authorised, 42.10m, 0m, "EUR", []);
        _provider.Answer = new StartResult.Authorised("psp_1");

        Result<StartedPayment> result = await Authorise();

        // The replay under the same key is what the second unit undoes; the read only said there is one.
        result.Value.Outcome.ShouldBe(StartOutcomes.Started);
        _steps.ShouldBe(["open", "find", "start", "apply"]);
        _provider.Requests.ShouldHaveSingleItem().ShouldBe(Start);
        _dispatcher.Sent.OfType<ApplyStartResultCommand>()
            .ShouldHaveSingleItem()
            .ShouldBe(new ApplyStartResultCommand(
                PaymentIntentId.First(new OrderId(Order)),
                new StartResult.Authorised("psp_1")));
    }

    [Fact]
    public async Task A_cancelled_payment_on_a_channel_that_cannot_be_asked_is_started_again()
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, true));
        _provider.Answer = new StartResult.Authorised("psp_1");

        Result<StartedPayment> result = await Authorise();

        result.Value.Outcome.ShouldBe(StartOutcomes.Started);
        _steps.ShouldBe(["open", "start", "apply"]);
        _provider.Finds.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, StartOutcomes.TakenAfterEnd)]
    [InlineData(false, StartOutcomes.Acknowledged)]
    public async Task A_cancelled_payment_its_provider_took_is_recorded_and_not_started_again(
        bool recorded,
        string outcome)
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, true));
        _dispatcher.Recorded = Result.Success(recorded);
        _provider.ReadByKey = true;
        _provider.Held = Captured;

        StartedPayment started = (await Authorise()).Value;

        started.ShouldBe(new StartedPayment(outcome, recorded ? Captured : null));
        _steps.ShouldBe(["open", "find", "record"], "a replay would be told the first answer and be voided");
        _dispatcher.Sent.OfType<RecordTakenAfterEndCommand>()
            .ShouldHaveSingleItem()
            .ShouldBe(new RecordTakenAfterEndCommand(PaymentIntentId.First(new OrderId(Order)), "psp_1"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_payment_taken_on_a_channel_that_cannot_be_asked_is_found_by_the_replays_reference(bool waiting)
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, true));
        _provider.Payment = Captured;
        _provider.Answer = waiting
            ? new StartResult.ActionRequired(
                "psp_1",
                new ProviderAction("redirect", "https://x"),
                DateTimeOffset.MaxValue)
            : new StartResult.Authorised("psp_1");

        (await Authorise()).Value.ShouldBe(new StartedPayment(StartOutcomes.TakenAfterEnd, Captured));

        _steps.ShouldBe(["open", "start", "record"]);
        _provider.Gets.ShouldBe(["psp_1"]);
    }

    [Fact]
    public async Task A_refused_record_is_the_commands_refusal()
    {
        Error refused = Error.Rule("payments.refused", "Refused.");
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, true));
        _dispatcher.Recorded = Result.Failure<bool>(refused);
        _provider.ReadByKey = true;
        _provider.Held = Captured;

        (await Authorise()).Error.ShouldBe(refused);
    }

    [Fact]
    public async Task A_pending_payment_is_started_again_without_being_asked_about()
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, false));
        _provider.ReadByKey = true;
        _provider.Answer = new StartResult.Authorised("psp_1");

        await Authorise();

        _steps.ShouldBe(["open", "start", "apply"]);
        _provider.Finds.ShouldBeEmpty();
        _provider.Gets.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_find_that_faults_starts_nothing()
    {
        _dispatcher.Opened = Result.Success(new OpenedPayment("second", Start, true));
        _provider.ReadByKey = true;
        _provider.FindFault = new PaymentProviderUnavailableException("down");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => Authorise());

        _steps.ShouldBe(["open", "find"], "the redelivery or the next check asks again");
    }

    private sealed class ScriptedDispatcher(List<string> steps) : IDispatcher
    {
        public Result<OpenedPayment> Opened { get; set; } = Result.Success(new OpenedPayment("second", null, false));

        /// <summary>Answers to the first opens, in turn, before <see cref="Opened"/> answers the rest.</summary>
        public Queue<Result<OpenedPayment>> OpenedInTurn { get; } = new();

        public Result Applied { get; set; } = Result.Success();

        public Result Settled { get; set; } = Result.Success();

        public Result<bool> Recorded { get; set; } = Result.Success(true);

        public List<object> Sent { get; } = [];

        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default)
        {
            Sent.Add(command);

            object answer = command switch
            {
                OpenPaymentCommand => Step("open", OpenedInTurn.TryDequeue(out var next) ? next : Opened),
                ApplyStartResultCommand => Step("apply", Applied),
                SettleUnansweredAttemptCommand => Step("settle", Settled),
                RecordTakenAfterEndCommand => Step("record", Recorded),
                _ => throw new NotSupportedException($"{command.GetType().Name} is not this handler's to send.")
            };

            return Task.FromResult((TResult)answer);
        }

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default) =>
            throw new NotSupportedException("The handler asks no query.");

        private object Step(string name, object answer)
        {
            steps.Add(name);
            return answer;
        }
    }

    /// <summary>Puts the provider's call in the same list the dispatcher writes its two into.</summary>
    private sealed class SteppedProvider(RecordingProvider inner, List<string> steps) : IPaymentProvider
    {
        public Task<StartResult> StartAsync(StartRequest request, CancellationToken ct)
        {
            steps.Add("start");
            return inner.StartAsync(request, ct);
        }

        public Task VoidAsync(VoidRequest request, CancellationToken ct) => inner.VoidAsync(request, ct);

        public Task<RefundResult> RefundAsync(RefundRequest request, CancellationToken ct) =>
            inner.RefundAsync(request, ct);

        public Task<ProviderCapabilities> CapabilitiesAsync(CancellationToken ct) => inner.CapabilitiesAsync(ct);

        public Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken ct) =>
            inner.CaptureAsync(request, ct);

        public Task<ProviderPayment?> GetAsync(string reference, CancellationToken ct) =>
            inner.GetAsync(reference, ct);

        public Task<ProviderPayment?> FindAsync(string key, CancellationToken ct)
        {
            steps.Add("find");
            return inner.FindAsync(key, ct);
        }

        public ProviderNotification ReadNotification(ProviderNotificationRequest request, DateTimeOffset now) =>
            inner.ReadNotification(request, now);
    }
}
