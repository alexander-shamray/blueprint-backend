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
        OrderId order = new(command.OrderId);

        // First, and held to commit, so a cancellation sees the pending intent or is seen by it (ADR-049).
        PaymentOrderRecord? record = await orders.LockAsync(order, ct);

        PaymentIntent? existing = await intents.GetAsync(order, ct);
        if (existing is not null)
        {
            // A resend is answered only when it asks for what was decided, so other money inherits nothing: the
            // saga asks for the authorisation amount again, a reconciliation for what the intent holds, the total
            // on a channel that does not hold (ADR-315).
            bool asked = command.Amount == existing.Amount ||
                (record is { IsPlaced: true } && command.Amount == record.AmountToAuthorise);
            if (!asked || !string.Equals(command.Currency, existing.Currency, StringComparison.Ordinal))
            {
                throw new PaymentMismatchException(
                    Mismatch(order, command, existing.Amount, existing.Currency, "the recorded payment"));
            }

            // ADR-246: a duplicate or a replay from the error queue faults too, rather than acknowledge the money.
            if (existing is { Status: PaymentIntentStatus.Unreturned })
                throw new PaymentMismatchException(UnreturnedPayment.Fault(existing));

            // No reference means no answer was recorded: pending, the provider is still to be asked; cancelled, a
            // payment it may have opened is still to be undone. Anything else has its answer and is acknowledged.
            bool unanswered =
                existing.Reference is null &&
                existing.Status is PaymentIntentStatus.Pending or PaymentIntentStatus.Cancelled;

            StartRequest? again = unanswered && record is { IsPlaced: true } ? Start(record, existing.Amount) : null;

            return Result.Success(
                new OpenedPayment(
                    existing.Channel,
                    again,
                    again is not null && existing.Status == PaymentIntentStatus.Cancelled));
        }

        // Money first: disagreeing with a placed order's authorisation amount, even a cancelled one's, is a fault.
        if (record is { IsPlaced: true } &&
            (command.Amount != record.AmountToAuthorise ||
                !string.Equals(command.Currency, record.Currency, StringComparison.Ordinal)))
        {
            throw new PaymentMismatchException(
                Mismatch(order, command, record.AmountToAuthorise, record.Currency, "the placed order"));
        }

        // Chosen once: the intent keeps it, and every later call for this payment goes where the first went.
        string channel = channels.Default;

        if (record is { IsCancelled: true })
        {
            intents.Add(
                PaymentIntent.Declined(
                    order,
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

        // ADR-315: a channel that holds is asked for the authorisation amount; one that does not for the total,
        // since a margin charged would be refunded. With no margin the two are one amount, and no provider is read.
        decimal amount = command.Amount;
        if (record.TotalAmount is { } total && total != command.Amount)
        {
            if (command.Hold is not { } hold || hold.Channel != channel)
                return Result.Success(new OpenedPayment(channel, null, false, HoldUnknown: true));

            amount = hold.Holds ? command.Amount : total;
        }

        intents.Add(PaymentIntent.Open(order, amount, command.Currency, channel, clock.GetUtcNow()));
        return Result.Success(new OpenedPayment(channel, Start(record, amount), false));

        StartRequest Start(PaymentOrderRecord placed, decimal asked) =>
            new(order.Value, placed.CustomerId!.Value, asked, command.Currency);
    }

    // Both sides, for the person at the error queue deciding whether the sender or the record is wrong.
    private static string Mismatch(
        OrderId order,
        OpenPaymentCommand command,
        decimal? amount,
        string? currency,
        string against) =>
        $"AuthorisePayment for {order} asks for {command.Amount} {command.Currency}; " +
        $"{against} holds {amount} {currency}.";
}
