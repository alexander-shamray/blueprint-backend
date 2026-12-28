using Common.Application;
using Payments.Application.Intents.AuthorisePayment;
using Payments.Application.Intents.StartPayment;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>§3.2's command is the bus's name for the work <see cref="StartPaymentCommand"/> does (ADR-253).</summary>
public class AuthorisePaymentHandlerTests
{
    private static readonly Guid Order = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly Dispatcher _dispatcher = new();

    private Task<Result> Authorise() =>
        new AuthorisePaymentHandler(_dispatcher).HandleAsync(
            new AuthorisePaymentCommand(Order, 42.10m, "EUR"),
            TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(StartOutcomes.Started)]
    [InlineData(StartOutcomes.Acknowledged)]
    [InlineData(StartOutcomes.NothingHeld)]
    [InlineData(StartOutcomes.TakenAfterEnd)]
    public async Task Whatever_the_work_came_to_the_delivery_is_done(string outcome)
    {
        _dispatcher.Answer = Result.Success(new StartedPayment(outcome));

        (await Authorise()).IsSuccess.ShouldBeTrue();

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(new StartPaymentCommand(
            PaymentIntentId.First(new OrderId(Order)),
            42.10m,
            "EUR"));
    }

    [Fact]
    public async Task A_later_attempt_starts_a_payment_of_its_own()
    {
        await new AuthorisePaymentHandler(_dispatcher).HandleAsync(
            new AuthorisePaymentCommand(Order, 56m, "EUR", 2),
            TestContext.Current.CancellationToken);

        _dispatcher.Sent.ShouldHaveSingleItem().ShouldBe(new StartPaymentCommand(
            PaymentIntentId.First(new OrderId(Order), 2),
            56m,
            "EUR"));
    }

    [Fact]
    public async Task A_refusal_is_the_commands_refusal()
    {
        Error refused = Error.Rule("payments.refused", "Refused.");
        _dispatcher.Answer = Result.Failure<StartedPayment>(refused);

        Result result = await Authorise();

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(refused);
    }

    private sealed class Dispatcher : IDispatcher
    {
        public Result<StartedPayment> Answer { get; set; } = Result.Success(new StartedPayment(StartOutcomes.Started));

        public List<object> Sent { get; } = [];

        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default)
        {
            Sent.Add(command);
            return Task.FromResult((TResult)(object)Answer);
        }

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default) =>
            throw new NotSupportedException("The handler asks no query.");
    }
}
