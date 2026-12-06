using Common.Application;
using Payments.Application.Intents.ApplyStartResult;
using Payments.Application.Intents.OpenPayment;
using Payments.Application.Provider;

namespace Payments.Application.Intents.StartPayment;

/// <summary>Opens the payment, asks the provider with no transaction open, and applies the answer (ADR-235).</summary>
/// <remarks>
/// It holds no repository: each of its two commands is a unit of work of its own (§6.3), and the provider's
/// answer may be a wait on a person, which no lock is held across.
/// </remarks>
public sealed class StartPaymentHandler(IDispatcher dispatcher, IPaymentChannels channels)
    : ICommandHandler<StartPaymentCommand, Result<string>>
{
    public async Task<Result<string>> HandleAsync(StartPaymentCommand command, CancellationToken ct)
    {
        Result<OpenedPayment> opened = await dispatcher.SendAsync(
            new OpenPaymentCommand(command.OrderId, command.Amount, command.Currency),
            ct);

        if (opened.IsFailure)
            return Result.Failure<string>(opened.Error);

        if (opened.Value.Start is not { } start)
            return Result.Success(StartOutcomes.Acknowledged);

        IPaymentProvider provider = channels.For(opened.Value.Channel);

        // ADR-253: a Start for a cancelled order opens a payment only to undo it, so a channel that can say it
        // holds none is asked first. A fault leaves here, and no Start is issued in the read's place.
        if (opened.Value.Cancelled &&
            (await provider.CapabilitiesAsync(ct)).ReadByKey &&
            await provider.FindAsync(start.IdempotencyKey, ct) is null)
        {
            return Result.Success(StartOutcomes.NothingHeld);
        }

        // A fault here leaves the intent pending, and the redelivery asks again under the same key.
        StartResult answer = await provider.StartAsync(start, ct);

        Result<StartApplied> applied = await dispatcher.SendAsync(
            new ApplyStartResultCommand(command.OrderId, answer),
            ct);

        if (applied.IsFailure)
            return Result.Failure<string>(applied.Error);

        // ADR-246: raised only after the unit committed, so the fault and the state that says where the money is
        // are both kept.
        if (applied.Value.Unreturned is { } unreturned)
            throw new PaymentMismatchException(unreturned);

        return Result.Success(StartOutcomes.Started);
    }
}
