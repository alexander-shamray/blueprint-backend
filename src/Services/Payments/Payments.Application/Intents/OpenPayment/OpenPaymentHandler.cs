using Common.Application;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Application.Intents.OpenPayment;

/// <summary>Commits a pending intent under the order's lock and calls no provider (ADR-235).</summary>
/// <remarks>
/// An intent whose provider's answer was never recorded is started again, so a redelivery finishes what a crash
/// between the two units left; <see cref="StartRequest.IdempotencyKey"/> makes the repeat the same payment.
/// </remarks>
public sealed class OpenPaymentHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IPaymentChannels channels,
    TimeProvider clock)
    : ICommandHandler<OpenPaymentCommand, Result<OpenedPayment>>
{
    public async Task<Result<OpenedPayment>> HandleAsync(OpenPaymentCommand command, CancellationToken ct)
    {
        PaymentIntentId payment = command.Payment;
        OrderId order = payment.Order;

        // First, and held to commit, so a cancellation sees the pending intent or is seen by it (ADR-049).
        PaymentOrderRecord? record = await orders.LockAsync(order, ct);

        // The record's amounts are one attempt's, and no other's command is held to them.
        bool recorded = record is not null && record.Attempt == payment.Attempt;

        PaymentIntent? existing = await intents.GetAsync(payment, ct);
        if (existing is not null)
        {
            // A resend is answered only when it asks for what was decided, so other money inherits nothing: the
            // saga asks for the authorisation amount again, a reconciliation for what the intent holds, the total
            // on a channel that does not hold (ADR-315). An ended attempt takes no money, whatever is asked.
            bool asked = command.Amount == existing.Amount ||
                existing.IsEndedAttempt ||
                (!payment.IsSupplement &&
                    recorded &&
                    record is { IsPlaced: true } &&
                    command.Amount == record.AmountToAuthorise);
            if (!asked || !string.Equals(command.Currency, existing.Currency, StringComparison.Ordinal))
            {
                throw new PaymentMismatchException(
                    Mismatch(command, existing.Amount, existing.Currency, "the recorded payment"));
            }

            // ADR-246: a duplicate or a replay from the error queue faults too, rather than acknowledge the money.
            if (existing is { Status: PaymentIntentStatus.Unreturned })
                throw new PaymentMismatchException(UnreturnedPayment.Fault(existing));

            // No reference means no answer was recorded: pending, the provider is still to be asked; cancelled, a
            // payment it may have opened is still to be undone. Anything else has its answer and is acknowledged, an
            // ended attempt too, once its end was said and its checks are over.
            bool unanswered =
                existing.Reference is null &&
                existing is not { IsSettledAttempt: true, NextCheckAt: null } &&
                existing.Status is PaymentIntentStatus.Pending or PaymentIntentStatus.Cancelled;

            StartRequest? again = unanswered && record is { IsPlaced: true } ? Start(record, existing.Amount) : null;

            return Result.Success(
                new OpenedPayment(
                    existing.Channel,
                    again,
                    again is not null && existing.Status == PaymentIntentStatus.Cancelled,
                    EndIsDue: again is not null &&
                        existing.IsEndedAttempt &&
                        record!.NoStartInFlight(clock.GetUtcNow()),
                    EndSaid: again is not null && existing.IsSettledAttempt));
        }

        if (payment.IsSupplement)
            return OpenSupplement(command, record);

        // One attempt is live at a time (ADR-413). A cancelled order opens none, so it waits for nothing.
        if (record is { IsCancelled: false } &&
            !(recorded && await PreviousAttempt.IsSettledAsync(intents, payment, ct)))
        {
            throw new PaymentOrderNotYetKnownException(
                $"{payment} waits for the attempt before it to hold nothing, and for its own amount.");
        }

        // Money first: disagreeing with a placed order's authorisation amount, even a cancelled one's, is a fault.
        if (recorded &&
            record is { IsPlaced: true } &&
            (command.Amount != record.AmountToAuthorise ||
                !string.Equals(command.Currency, record.Currency, StringComparison.Ordinal)))
        {
            throw new PaymentMismatchException(
                Mismatch(command, record.AmountToAuthorise, record.Currency, "the placed order"));
        }

        // Chosen once: the intent keeps it, and every later call for this payment goes where the first went.
        string channel = record?.Channel ?? channels.Default;

        if (record is { IsCancelled: true })
        {
            intents.Add(
                PaymentIntent.Declined(
                    payment,
                    command.Amount,
                    command.Currency,
                    channel,
                    DeclineReasons.OrderCancelled,
                    clock.GetUtcNow()));
            return Result.Success(new OpenedPayment(channel, null, false));
        }

        // §3.2: a missing record is a wait, not a decline, so the endpoint's delayed redelivery takes it.
        if (record is not { IsPlaced: true })
            throw new PaymentOrderNotYetKnownException($"No OrderPlaced has reached Payments for {order}.");

        if (!channels.Offers(channel))
            return Unknown(command, channel);

        // ADR-315: a channel that holds is asked for the authorisation amount; one that does not for the total,
        // since a margin charged would be refunded. With no margin the two are one amount, and no provider is read.
        decimal amount = command.Amount;
        if (record.TotalAmount is { } total && total != command.Amount)
        {
            if (command.Hold is not { } hold || hold.Channel != channel)
                return Result.Success(new OpenedPayment(channel, null, false, HoldUnknown: true));

            amount = hold.Holds ? command.Amount : total;
        }

        intents.Add(PaymentIntent.Open(payment, amount, command.Currency, channel, clock.GetUtcNow()));
        return Result.Success(new OpenedPayment(channel, Start(record, amount), false));

        StartRequest Start(PaymentOrderRecord placed, decimal asked) =>
            new(payment.Key, order.Value, placed.CustomerId!.Value, asked, command.Currency);
    }

    /// <summary>Opens a supplement for what its customer agreed to, whatever its channel holds (ADR-372).</summary>
    private Result<OpenedPayment> OpenSupplement(OpenPaymentCommand command, PaymentOrderRecord? record)
    {
        PaymentIntentId payment = command.Payment;
        PaymentSupplement? accepted = record?.SupplementOf(payment);

        // ADR-028's comparison: the amount the acceptance named, which Payments holds and the command only repeats.
        if (accepted is { Amount: { } amount } &&
            (command.Amount != amount ||
                !string.Equals(command.Currency, accepted.Currency, StringComparison.Ordinal)))
        {
            throw new PaymentMismatchException(
                Mismatch(command, amount, accepted.Currency, "the accepted proposal"));
        }

        string channel = record?.Channel ?? channels.Default;

        if (record?.EndedBecause(payment) is { } ended)
        {
            intents.Add(
                PaymentIntent.Declined(payment, command.Amount, command.Currency, channel, ended, clock.GetUtcNow()));
            return Result.Success(new OpenedPayment(channel, null, false));
        }

        if (record is not { IsPlaced: true } || accepted is not { Amount: not null })
            throw new PaymentOrderNotYetKnownException($"No accepted supplement has reached Payments for {payment}.");

        if (!channels.Offers(channel))
            return Unknown(command, channel);

        intents.Add(PaymentIntent.Open(payment, command.Amount, command.Currency, channel, clock.GetUtcNow()));
        return Result.Success(
            new OpenedPayment(
                channel,
                new StartRequest(
                    payment.Key,
                    payment.Order.Value,
                    record.CustomerId!.Value,
                    command.Amount,
                    command.Currency),
                false));
    }

    /// <summary>Declines a payment whose order asked for a channel that takes no new payment: no redelivery would
    /// change that, and the default is not what the customer chose.</summary>
    private Result<OpenedPayment> Unknown(OpenPaymentCommand command, string channel)
    {
        intents.Add(
            PaymentIntent.Declined(
                command.Payment,
                command.Amount,
                command.Currency,
                channel,
                DeclineReasons.ChannelUnknown,
                clock.GetUtcNow()));
        return Result.Success(new OpenedPayment(channel, null, false));
    }

    // Both sides, for the person at the error queue deciding whether the sender or the record is wrong.
    private static string Mismatch(
        OpenPaymentCommand command,
        decimal? amount,
        string? currency,
        string against) =>
        $"The authorisation of {command.Payment} asks for {command.Amount} {command.Currency}; " +
        $"{against} holds {amount} {currency}.";
}
