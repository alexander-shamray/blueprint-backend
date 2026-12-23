using Common.Application;
using Payments.Application.Intents.StartPayment;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Application.Intents.AuthoriseSupplement;

/// <summary>Has the supplement started as the first payment is (ADR-235, ADR-372).</summary>
public sealed class AuthoriseSupplementHandler(IDispatcher dispatcher)
    : ICommandHandler<AuthoriseSupplementCommand, Result>
{
    public async Task<Result> HandleAsync(AuthoriseSupplementCommand command, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new StartPaymentCommand(
                new PaymentIntentId(new OrderId(command.OrderId), command.Sequence),
                command.Amount,
                command.Currency),
            ct);
}
