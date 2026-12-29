using Common.Application;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.EndAttempt;

/// <summary>Ends what still waits, under the order's lock, by the intent as it is read there (ADR-049).</summary>
/// <remarks>
/// An attempt with its verdict is left alone, since that verdict is the answer. A void that fails leaves here with
/// nothing recorded, and one whose commit failed is made again under the same key, a replay (ADR-234).
/// </remarks>
public sealed class SettleAttemptHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IPaymentChannels channels,
    TimeProvider clock)
    : ICommandHandler<SettleAttemptCommand, Result<AttemptStep>>
{
    private static readonly Result<AttemptStep> Done = Result.Success(new AttemptStep(null, null));

    public async Task<Result<AttemptStep>> HandleAsync(SettleAttemptCommand command, CancellationToken ct)
    {
        PaymentIntentId payment = command.Payment;

        // First, and held to commit, so a notification, a cancellation and this end are applied one after the other.
        PaymentOrderRecord? record = await orders.LockAsync(payment.Order, ct);

        // The cancellation has a verdict of its own, and ends the attempt itself.
        if (record is { IsCancelled: true })
            return Done;

        PaymentIntent? intent = await intents.GetAsync(payment, ct);
        DateTimeOffset now = clock.GetUtcNow();

        if (intent is null)
        {
            intents.Add(await NeverOpenedAsync(payment, record, now, ct));
        }
        else if (intent.Status != PaymentIntentStatus.Pending)
        {
            return Done;
        }
        else if (intent.Reference is { } reference)
        {
            if (command.Reading == AttemptReading.None)
                return Result.Success(new AttemptStep(intent.Channel, reference));

            // No protocol defines the void of a payment somebody else voided, which a provider may refuse for ever.
            if (command.Reading != AttemptReading.Voided)
                await channels.For(intent.Channel).VoidAsync(new VoidRequest(payment.Key, reference), ct);

            intent.EndAttempt(now, settled: true);
        }
        else
        {
            // The provider is being asked at this moment: its answer finds the attempt ended, and is undone first.
            intent.EndAttempt(now, settled: false);
        }

        // In the unit that ends the intent, settled or not: the wait for an unsettled one is measured from here.
        await orders.RecordAttemptEndedAsync(payment.Order, payment.Attempt, now, ct);
        return Done;
    }

    /// <summary>The end that overtook its attempt's opening, kept so that the late command opens nothing.</summary>
    private async Task<PaymentIntent> NeverOpenedAsync(
        PaymentIntentId payment,
        PaymentOrderRecord? record,
        DateTimeOffset now,
        CancellationToken ct)
    {
        // A later attempt's amount comes on another queue, so its end waits for it as it does for the order (§3.2).
        if (record is not { IsPlaced: true, AmountToAuthorise: { } amount, Currency: { } currency } ||
            payment.Attempt > record.Attempt)
        {
            throw new PaymentOrderNotYetKnownException($"The end of {payment} waits for its order and its amount.");
        }

        // Said now, it would let the next attempt open beside an earlier one still live (ADR-413).
        if (!await PreviousAttempt.IsSettledAsync(intents, payment, ct))
            throw new PaymentOrderNotYetKnownException($"The end of {payment} waits for the attempt before it.");

        return PaymentIntent.NeverOpened(payment, amount, currency, record.Channel ?? channels.Default, now);
    }
}
