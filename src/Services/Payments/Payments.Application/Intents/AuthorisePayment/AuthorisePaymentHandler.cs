using Common.Application;
using Payments.Application.Intents.StartPayment;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Application.Intents.AuthorisePayment;

/// <summary>Has the payment started, and answers the bus only whether that was refused (ADR-235).</summary>
/// <remarks>ADR-253: the work is <see cref="StartPaymentCommand"/>'s, which the reconciliation loop sends.</remarks>
public sealed class AuthorisePaymentHandler(IDispatcher dispatcher)
    : ICommandHandler<AuthorisePaymentCommand, Result>
{
    public async Task<Result> HandleAsync(AuthorisePaymentCommand command, CancellationToken ct)
    {
        // Result<StartedPayment> is a Result, and a delivery is done whichever outcome the work came to.
        return await dispatcher.SendAsync(
            new StartPaymentCommand(
                PaymentIntentId.First(new OrderId(command.OrderId), command.Attempt),
                command.Amount,
                command.Currency),
            ct);
    }
}
