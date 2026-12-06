using Common.Application;
using Payments.Application.Intents.AuthorisePayment;
using Payments.Application.Provider;
using Payments.Application.Reconciliation;
using Payments.Application.Reconciliation.ApplyProviderStatus;
using Payments.Application.Reconciliation.ReconcilePayment;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>ADR-252: the provider is asked with no unit of work open, and its answer applied in one.</summary>
public class ReconcilePaymentHandlerTests
{
    private static readonly Guid Order = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly List<string> _steps = [];
    private readonly Dispatcher _dispatcher;
    private readonly RecordingProvider _provider = new();
    private readonly OneChannel _channels;

    public ReconcilePaymentHandlerTests()
    {
        _dispatcher = new Dispatcher(_steps);
        _channels = new OneChannel(_provider);
    }

    private async Task<string> Reconcile(string? reference, bool closing = false)
    {
        Result<string> result = await new ReconcilePaymentHandler(_dispatcher, _channels).HandleAsync(
            new ReconcilePaymentCommand(Order, "second", reference, 42.10m, "EUR", closing),
            TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        return result.Value;
    }

    [Fact]
    public async Task The_provider_is_asked_on_the_intents_channel_and_its_answer_applied()
    {
        ProviderPayment answer = new("psp_1", ProviderPayment.Authorised, 42.10m, 0m, "EUR", []);
        _provider.Payment = answer;
        _dispatcher.Applied = ReconciliationOutcomes.Settled;

        (await Reconcile("psp_1", closing: true)).ShouldBe(ReconciliationOutcomes.Settled);

        _provider.Gets.ShouldBe(["psp_1"]);
        _channels.Asked.ShouldBe(["second"], "the channel the payment was opened on, not the default of the moment");
        _dispatcher.Sent
            .ShouldHaveSingleItem()
            .ShouldBe(new ApplyProviderStatusCommand(Order, "psp_1", answer, true));
    }

    [Fact]
    public async Task A_payment_the_provider_does_not_know_is_still_applied_so_it_can_be_closed()
    {
        _provider.Payment = null;
        _dispatcher.Applied = ReconciliationOutcomes.Unknown;

        (await Reconcile("psp_1")).ShouldBe(ReconciliationOutcomes.Unknown);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(new ApplyProviderStatusCommand(Order, "psp_1", null, false));
    }

    [Fact]
    public async Task A_payment_with_no_reference_has_start_issued_again()
    {
        (await Reconcile(null)).ShouldBe(ReconciliationOutcomes.Restarted);

        _provider.Gets.ShouldBeEmpty();
        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(new AuthorisePaymentCommand(Order, 42.10m, "EUR"));
    }

    [Fact]
    public async Task A_start_that_fails_again_is_the_callers_fault_to_back_off_on()
    {
        _dispatcher.Authorised = Result.Failure(Error.Rule("payment.order_not_placed", "not placed"));

        Result<string> result = await new ReconcilePaymentHandler(_dispatcher, _channels).HandleAsync(
            new ReconcilePaymentCommand(Order, "second", null, 42.10m, "EUR", false),
            TestContext.Current.CancellationToken);

        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task A_provider_that_cannot_answer_applies_nothing()
    {
        _provider.GetFault = new PaymentProviderUnavailableException("down");

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => Reconcile("psp_1"));

        _dispatcher.Sent.ShouldBeEmpty();
    }

    private sealed class Dispatcher(List<string> steps) : IDispatcher
    {
        public string Applied { get; set; } = ReconciliationOutcomes.Pending;

        public Result Authorised { get; set; } = Result.Success();

        public List<object> Sent { get; } = [];

        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default)
        {
            Sent.Add(command);
            steps.Add(command.GetType().Name);

            object answer = command switch
            {
                ApplyProviderStatusCommand => Result.Success(Applied),
                AuthorisePaymentCommand => Authorised,
                _ => throw new NotSupportedException($"{command.GetType().Name} is not this handler's to send.")
            };

            return Task.FromResult((TResult)answer);
        }

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default) =>
            throw new NotSupportedException("The handler asks no query.");
    }
}
