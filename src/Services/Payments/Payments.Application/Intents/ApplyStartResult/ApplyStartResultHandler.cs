using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Application.Refunds;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;

namespace Payments.Application.Intents.ApplyStartResult;

/// <summary>Applies the provider's answer to Start under the order's lock, by the intent's status (ADR-235).</summary>
/// <remarks>
/// An answer for an order cancelled meanwhile is undone and raises nothing, since the cancellation raised the
/// verdict (ADR-049). An attempt ended meanwhile has not said so, and does here once nothing is held.
/// </remarks>
public sealed class ApplyStartResultHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IRefundRepository refunds,
    IPaymentChannels channels,
    TimeProvider clock,
    ILogger<ApplyStartResultHandler> log)
    : ICommandHandler<ApplyStartResultCommand, Result>
{
    // §13.4's Information line for a business event, compiled once (CA1848, ADR-019); never the payer.
    private static readonly Action<ILogger, Guid, string, Exception?> Authorised =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Information,
            new EventId(1, nameof(Authorised)),
            "Payment authorised for order {OrderId} as {Reference}.");

    // Never the action: its value is a bearer's (ADR-235).
    private static readonly Action<ILogger, Guid, string, Exception?> AwaitingCustomer =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Information,
            new EventId(2, nameof(AwaitingCustomer)),
            "Payment for order {OrderId} awaits its customer as {Reference}.");

    private static readonly Action<ILogger, Guid, string, Exception?> UndoneAfterCancellation =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Information,
            new EventId(3, nameof(UndoneAfterCancellation)),
            "The payment for order {OrderId} was ended while its provider was asked; {Reference} was undone.");

    private static readonly Action<ILogger, Guid, string, Exception?> DueOnDelivery =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Information,
            new EventId(4, nameof(DueOnDelivery)),
            "Payment for order {OrderId} is due on delivery as {Reference}; nothing is held.");

    private static readonly Action<ILogger, Guid, string, Exception?> TakenInOneStep =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Information,
            new EventId(5, nameof(TakenInOneStep)),
            "Payment for order {OrderId} was taken in one step as {Reference}.");

    public async Task<Result> HandleAsync(ApplyStartResultCommand command, CancellationToken ct)
    {
        OrderId order = command.Payment.Order;

        // First, and held to commit, so a cancellation and this answer are applied one after the other (ADR-049).
        PaymentOrderRecord? record = await orders.LockAsync(order, ct);

        PaymentIntent intent = await intents.GetAsync(command.Payment, ct)
            ?? throw new InvariantViolationException(
                $"An answer to Start arrived for {command.Payment}, which has no intent.");

        IPaymentProvider provider = channels.For(intent.Channel);
        DateTimeOffset now = clock.GetUtcNow();

        if (intent.Status == PaymentIntentStatus.Pending)
        {
            switch (command.Answer)
            {
                case StartResult.Authorised authorised:
                    if (intent.Authorise(authorised.Reference, now))
                        Authorised(log, order.Value, authorised.Reference, null);
                    break;

                case StartResult.Declined declined:
                    intent.Decline(declined.Reason, now);
                    break;

                case StartResult.ActionRequired waiting:
                    PaymentAction action = new(waiting.Action.Kind, waiting.Action.Payload, waiting.ExpiresAt);
                    if (intent.RequireAction(waiting.Reference, action, now))
                        AwaitingCustomer(log, order.Value, waiting.Reference, null);
                    break;

                case StartResult.OnDelivery due:
                    if (intent.ConfirmOnDelivery(due.Reference, now))
                        DueOnDelivery(log, order.Value, due.Reference, null);
                    break;

                // ADR-387: as the same channel's later report of the capture is applied.
                case StartResult.Captured taken:
                    if (intent.TakeInOneStep(taken.Reference, now))
                    {
                        TakenInOneStep(log, order.Value, taken.Reference, null);
                        OneStepCapture.Check(log, intent, record);
                    }

                    break;

                default:
                    throw new InvalidOperationException($"Unknown answer {command.Answer.GetType().Name}.");
            }

            return Result.Success();
        }

        // Anything else has its answer already, and the second report of an outcome changes nothing.
        if (intent is not { Status: PaymentIntentStatus.Cancelled, Reference: null })
            return Result.Success();

        string? undone = command.Answer switch
        {
            StartResult.Authorised authorised => authorised.Reference,
            StartResult.ActionRequired waiting => waiting.Reference,
            StartResult.Captured taken => taken.Reference,
            _ => null
        };

        // Nothing was opened, and a repeat of the key is given this same answer, so an ended attempt holds nothing.
        if (undone is null)
        {
            intent.SettleEndedAttempt(now);
            return Result.Success();
        }

        // The void key and the refund id make a retry of this unit a replay at the provider. The cancellation's
        // decline is already out, so a failed return rolls back and faults; a replay from the error queue asks again.
        if (command.Answer is StartResult.Captured captured)
        {
            (Refund refund, RefundResult returned) = await ReturnAsync(provider, intent, captured, now, ct);

            if (returned is not RefundResult.Succeeded)
                throw new PaymentMismatchException(Fault(intent, captured, returned));

            refunds.Add(refund);
            refund.Succeed(intent.Channel, now, intent.EndedAttempt);
        }
        else
        {
            await provider.VoidAsync(new VoidRequest(intent.Id.Key, undone), ct);
        }

        // An answer that waited for the customer held nothing, so a hold reported after its void is news (ADR-255).
        UndoneStart? how = command.Answer switch
        {
            StartResult.Captured => UndoneStart.Refunded,
            StartResult.Authorised => UndoneStart.Voided,
            _ => null
        };

        intent.RecordSettledReference(undone, now, how);
        UndoneAfterCancellation(log, order.Value, undone, null);

        return Result.Success();
    }

    /// <summary>Asks for the money back under the order's one-step id, and hands back the refund to record.</summary>
    private static async Task<(Refund Refund, RefundResult Answer)> ReturnAsync(
        IPaymentProvider provider,
        PaymentIntent intent,
        StartResult.Captured taken,
        DateTimeOffset now,
        CancellationToken ct)
    {
        // ADR-387: the id and the body the release before sent, so a retry that crosses the two is a replay.
        RefundRequest request = new(
            RefundIds.OneStep(intent.Id, intent.RefundIdKey),
            taken.Reference,
            intent.Amount,
            intent.Currency,
            DeclineReasons.OneStepUnsupported);

        Refund refund = Refund.Requested(
            new RefundId(request.RefundId),
            intent.Id,
            request.Reference,
            request.Amount,
            request.Currency,
            request.Reason,
            now);

        return (refund, await provider.RefundAsync(request, ct));
    }

    // For a person: the cancellation's decline is out, and the money it says was not taken is not back.
    private static string Fault(PaymentIntent intent, StartResult.Captured taken, RefundResult returned)
    {
        string outcome = returned is RefundResult.Declined refused ? $"refused: {refused.Reason}" : "pending";
        return $"The {intent.Channel} channel took {intent.Amount} {intent.Currency} for {intent.Id} in one step " +
            $"as {taken.Reference}, and its return is {outcome}.";
    }
}
