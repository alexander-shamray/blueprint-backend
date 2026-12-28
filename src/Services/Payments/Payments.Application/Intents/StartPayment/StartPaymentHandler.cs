using Common.Application;
using Payments.Application.Intents.ApplyStartResult;
using Payments.Application.Intents.EndAttempt;
using Payments.Application.Intents.OpenPayment;
using Payments.Application.Intents.RecordTakenAfterEnd;
using Payments.Application.Provider;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.StartPayment;

/// <summary>Opens the payment, asks the provider with no transaction open, and applies the answer (ADR-235).</summary>
/// <remarks>
/// It holds no repository: each command it dispatches is a unit of work of its own (§6.3), and the provider's
/// answer may be a wait on a person, which no lock is held across.
/// </remarks>
public sealed class StartPaymentHandler(IDispatcher dispatcher, IPaymentChannels channels)
    : ICommandHandler<StartPaymentCommand, Result<StartedPayment>>
{
    public async Task<Result<StartedPayment>> HandleAsync(StartPaymentCommand command, CancellationToken ct)
    {
        OpenPaymentCommand open = new(command.Payment, command.Amount, command.Currency);
        Result<OpenedPayment> opened = await dispatcher.SendAsync(open, ct);

        // ADR-315: an order with a margin opens once its channel has said whether it holds, read here, with no unit
        // open, as Start is. A default that moved meanwhile faults, and the redelivery reads the new one.
        if (opened is { IsSuccess: true, Value: { HoldUnknown: true, Channel: var channel } })
        {
            // A channel that holds but captures only in full would refuse the despatch's capture of the total.
            ProviderCapabilities capabilities = await channels.For(channel).CapabilitiesAsync(ct);
            bool holds = capabilities is { HoldBeforeCapture: true, PartialCapture: true };
            opened = await dispatcher.SendAsync(open with { Hold = new ChannelHold(channel, holds) }, ct);

            if (opened is { IsSuccess: true, Value.HoldUnknown: true })
                throw new InvalidOperationException($"The default payment channel moved from {channel} while read.");
        }

        if (opened.IsFailure)
            return Result.Failure<StartedPayment>(opened.Error);

        if (opened.Value.Start is not { } start)
            return Result.Success(new StartedPayment(StartOutcomes.Acknowledged));

        IPaymentProvider provider = channels.For(opened.Value.Channel);

        // ADR-253: a Start for a cancelled order opens a payment only to undo it, so a channel that can say it
        // holds none is asked first. A fault leaves here, and no Start is issued in the read's place.
        bool asked = false;
        if (opened.Value.Cancelled)
        {
            asked = (await provider.CapabilitiesAsync(ct)).ReadByKey;
            if (asked)
            {
                ProviderPayment? held = await provider.FindAsync(start.IdempotencyKey, ct);

                if (held is null || (opened.Value.EndIsDue && held.Status == ProviderPayment.Voided))
                    return await NothingHeldAsync(command.Payment, opened.Value, held?.Reference, ct);

                if (held.Status == ProviderPayment.Captured)
                    return await TakenAsync(command.Payment, held, ct);
            }
            else if (opened.Value.EndSaid)
            {
                // Its end was said, and with no read by key another Start could only open a payment to be undone, at
                // every check (ADR-413).
                return Result.Success(new StartedPayment(StartOutcomes.NothingHeld));
            }
        }

        // A fault here leaves the intent pending, and the redelivery asks again under the same key.
        StartResult answer = await provider.StartAsync(start, ct);

        // ADR-417: a replay is the first answer told again, so where the key cannot be read the reference is.
        if (opened.Value.Cancelled &&
            !asked &&
            Waiting(answer) is { } reference &&
            await provider.GetAsync(reference, ct) is { Status: ProviderPayment.Captured } taken)
        {
            return await TakenAsync(command.Payment, taken, ct);
        }

        Result applied = await dispatcher.SendAsync(
            new ApplyStartResultCommand(command.Payment, answer),
            ct);

        if (applied.IsFailure)
            return Result.Failure<StartedPayment>(applied.Error);

        return Result.Success(new StartedPayment(StartOutcomes.Started));
    }

    /// <summary>The payment an answer says was not yet taken; null for every other answer.</summary>
    private static string? Waiting(StartResult answer) =>
        answer switch
        {
            StartResult.Authorised authorised => authorised.Reference,
            StartResult.ActionRequired waiting => waiting.Reference,
            _ => null
        };

    /// <summary>Records money taken for a payment nobody wants, which the reconciliation loop returns.</summary>
    private async Task<Result<StartedPayment>> TakenAsync(
        PaymentIntentId payment,
        ProviderPayment taken,
        CancellationToken ct)
    {
        Result<bool> recorded = await dispatcher.SendAsync(
            new RecordTakenAfterEndCommand(payment, taken.Reference),
            ct);

        if (recorded.IsFailure)
            return Result.Failure<StartedPayment>(recorded.Error);

        // Not recorded: another unit recorded the reference since the read, and undid the payment or owes it back.
        return Result.Success(
            recorded.Value
                ? new StartedPayment(StartOutcomes.TakenAfterEnd, taken)
                : new StartedPayment(StartOutcomes.Acknowledged));
    }

    /// <param name="payment">The cancelled payment its provider was read about.</param>
    /// <param name="opened">What the first unit left, judged before that read.</param>
    /// <param name="voided">The payment found voided under the key; null where none was found.</param>
    /// <param name="ct">The command's own token.</param>
    private async Task<Result<StartedPayment>> NothingHeldAsync(
        PaymentIntentId payment,
        OpenedPayment opened,
        string? voided,
        CancellationToken ct)
    {
        // Before the end is due the read may be ahead of a Start in flight, and the check still owed asks again.
        // Once it was said, only a payment to record is news.
        if (opened.EndIsDue && (voided is not null || !opened.EndSaid))
        {
            Result settled = await dispatcher.SendAsync(new SettleUnansweredAttemptCommand(payment, voided), ct);

            if (settled.IsFailure)
                return Result.Failure<StartedPayment>(settled.Error);
        }

        return Result.Success(new StartedPayment(StartOutcomes.NothingHeld));
    }
}
