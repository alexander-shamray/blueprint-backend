using Common.Application;
using Payments.Application.Intents.ApplyStartResult;
using Payments.Application.Intents.OpenPayment;
using Payments.Application.Provider;

namespace Payments.Application.Intents.AuthorisePayment;

/// <summary>Opens the payment, asks the provider with no transaction open, and applies the answer (ADR-235).</summary>
/// <remarks>
/// It holds no repository: each of its two commands is a unit of work of its own (§6.3), and the provider's
/// answer may be a wait on a person, which no lock is held across.
/// </remarks>
public sealed class AuthorisePaymentHandler(IDispatcher dispatcher, IPaymentChannels channels)
    : ICommandHandler<AuthorisePaymentCommand, Result>
{
    public async Task<Result> HandleAsync(AuthorisePaymentCommand command, CancellationToken ct)
    {
        Result<OpenedPayment> opened = await dispatcher.SendAsync(
            new OpenPaymentCommand(command.OrderId, command.Amount, command.Currency),
            ct);

        if (opened.IsFailure)
            return Result.Failure(opened.Error);

        if (opened.Value.Start is not { } start)
            return Result.Success();

        // A fault here leaves the intent pending, and the redelivery asks again under the same key.
        StartResult answer = await channels.For(opened.Value.Channel).StartAsync(start, ct);

        Result<StartApplied> applied = await dispatcher.SendAsync(
            new ApplyStartResultCommand(command.OrderId, answer),
            ct);

        if (applied.IsFailure)
            return Result.Failure(applied.Error);

        // ADR-246: raised only after the unit committed, so the fault and the state that says where the money is
        // are both kept.
        if (applied.Value.Unreturned is { } unreturned)
            throw new PaymentMismatchException(unreturned);

        return Result.Success();
    }
}
