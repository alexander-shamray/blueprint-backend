using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Application.Intents.AuthorisePayment;

public sealed class AuthorisePaymentHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IPaymentChannels channels,
    TimeProvider clock,
    ILogger<AuthorisePaymentHandler> log)
    : ICommandHandler<AuthorisePaymentCommand, Result>
{
    // §13.4's Information line for a business event, compiled once (CA1848, ADR-019); never the payer.
    private static readonly Action<ILogger, Guid, string, Exception?> Authorised =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Information,
            new EventId(1, nameof(Authorised)),
            "Payment authorised for order {OrderId} as {Reference}.");

    public async Task<Result> HandleAsync(AuthorisePaymentCommand command, CancellationToken ct)
    {
        OrderId order = new(command.OrderId);

        // First, and held to commit, so a cancellation cannot land between the check and the charge (ADR-049).
        PaymentOrderRecord? record = await orders.LockAsync(order, ct);

        PaymentIntent? existing = await intents.GetAsync(order, ct);
        if (existing is not null)
        {
            // A resend is answered only when it asks for what was decided, so other money inherits nothing.
            if (command.Amount != existing.Amount ||
                !string.Equals(command.Currency, existing.Currency, StringComparison.Ordinal))
            {
                throw new PaymentMismatchException(
                    Mismatch(order, command, existing.Amount, existing.Currency, "the recorded payment"));
            }

            // Acknowledged, not answered again: the staged verdict reaches the saga, where a second is not idempotent.
            return Result.Success();
        }

        // Money first: disagreeing with a placed order's total, even a cancelled one's, is a fault, not a decline.
        if (record is { IsPlaced: true } &&
            (command.Amount != record.TotalAmount ||
                !string.Equals(command.Currency, record.Currency, StringComparison.Ordinal)))
        {
            throw new PaymentMismatchException(
                Mismatch(order, command, record.TotalAmount, record.Currency, "the placed order"));
        }

        if (record is { IsCancelled: true })
        {
            intents.Add(
                PaymentIntent.Declined(
                    order,
                    command.Amount,
                    command.Currency,
                    channels.Default,
                    DeclineReasons.OrderCancelled,
                    clock.GetUtcNow()));
            return Result.Success();
        }

        // §3.2: a missing record is a wait, not a decline, so the endpoint's delayed redelivery takes it.
        if (record is not { IsPlaced: true })
            throw new PaymentOrderNotYetKnownException($"No OrderPlaced has reached Payments for {order}.");

        // Chosen once: the intent keeps it, and every later call for this payment goes where this one went.
        string channel = channels.Default;
        IPaymentProvider provider = channels.For(channel);
        StartResult verdict = await provider.StartAsync(
            new StartRequest(order.Value, record.CustomerId!.Value, command.Amount, command.Currency),
            ct);

        if (verdict is StartResult.Authorised authorised)
            Authorised(log, order.Value, authorised.Reference, null);

        // ADR-234: an intent cannot yet wait on a customer, so the payment is cancelled before it is declined.
        if (verdict is StartResult.ActionRequired waiting)
        {
            await provider.VoidAsync(new VoidRequest(order.Value, waiting.Reference), ct);
            verdict = new StartResult.Declined(DeclineReasons.ActionUnsupported);
        }

        // ADR-234: nothing here can yet refund a cancelled order, so money taken in one step goes back at once.
        if (verdict is StartResult.Captured taken)
        {
            RefundResult returned = await provider.RefundAsync(
                new RefundRequest(
                    RefundRequest.OneStepRefundId(order.Value),
                    taken.Reference,
                    command.Amount,
                    command.Currency,
                    DeclineReasons.OneStepUnsupported),
                ct);

            // Taken and not yet returned is for a person: a decline would tell the saga nothing was charged, and
            // nothing here would learn that an accepted refund later failed.
            if (returned is not RefundResult.Succeeded)
            {
                string outcome = returned is RefundResult.Declined refused ? $"refused: {refused.Reason}" : "pending";
                throw new PaymentMismatchException(
                    $"The {channel} channel took {command.Amount} {command.Currency} for {order} in one step as " +
                    $"{taken.Reference}, and its return is {outcome}.");
            }

            verdict = new StartResult.Declined(DeclineReasons.OneStepUnsupported);
        }

        DateTimeOffset now = clock.GetUtcNow();
        intents.Add(verdict switch
        {
            StartResult.Authorised a =>
                PaymentIntent.Authorised(order, command.Amount, command.Currency, channel, a.Reference, now),
            StartResult.Declined d =>
                PaymentIntent.Declined(order, command.Amount, command.Currency, channel, d.Reason, now),
            _ => throw new InvalidOperationException($"Unknown verdict {verdict.GetType().Name}.")
        });

        return Result.Success();
    }

    // Both sides, for the person at the error queue deciding whether the sender or the record is wrong.
    private static string Mismatch(
        OrderId order,
        AuthorisePaymentCommand command,
        decimal? amount,
        string? currency,
        string against) =>
        $"AuthorisePayment for {order} asks for {command.Amount} {command.Currency}; " +
        $"{against} holds {amount} {currency}.";
}
