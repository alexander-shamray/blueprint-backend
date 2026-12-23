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
/// The order may have been cancelled while the provider was asked. The cancellation raised the verdict
/// (ADR-049), so an answer found then is undone at the provider and raises nothing.
/// </remarks>
public sealed class ApplyStartResultHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IRefundRepository refunds,
    IPaymentChannels channels,
    TimeProvider clock,
    ILogger<ApplyStartResultHandler> log)
    : ICommandHandler<ApplyStartResultCommand, Result<StartApplied>>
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

    public async Task<Result<StartApplied>> HandleAsync(ApplyStartResultCommand command, CancellationToken ct)
    {
        OrderId order = command.Payment.Order;

        // First, and held to commit, so a cancellation and this answer are applied one after the other (ADR-049).
        await orders.LockAsync(order, ct);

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

                // ADR-234: money taken in one step goes back at once, as a refund of its own (ADR-258).
                // ADR-246: money not returned is committed before the fault, so a cancellation finds it and is silent.
                case StartResult.Captured taken:
                    (Refund refund, RefundResult returned) = await ReturnAsync(provider, intent, taken, now, ct);
                    refunds.Add(refund);

                    if (returned is not RefundResult.Succeeded)
                    {
                        // Unreturned first: only money that was taken awaits a refund's settlement.
                        intent.HoldUnreturned(taken.Reference);
                        RefundAnswers.Record(refund, returned, intent, now);
                        return Result.Success(new StartApplied(Fault(intent, taken, returned)));
                    }

                    refund.Succeed(intent.Channel, now);
                    intent.Decline(DeclineReasons.OneStepUnsupported, now);
                    break;

                default:
                    throw new InvalidOperationException($"Unknown answer {command.Answer.GetType().Name}.");
            }

            return Result.Success(StartApplied.Recorded);
        }

        // ADR-246: a rerun of this unit after a commit that landed still hands its caller the fault.
        if (intent.Status == PaymentIntentStatus.Unreturned)
            return Result.Success(new StartApplied(UnreturnedPayment.Fault(intent)));

        // Anything else has its answer already, and the second report of an outcome changes nothing.
        if (intent is not { Status: PaymentIntentStatus.Cancelled, Reference: null })
            return Result.Success(StartApplied.Recorded);

        string? undone = command.Answer switch
        {
            StartResult.Authorised authorised => authorised.Reference,
            StartResult.ActionRequired waiting => waiting.Reference,
            StartResult.Captured taken => taken.Reference,
            _ => null
        };

        if (undone is null)
            return Result.Success(StartApplied.Recorded);

        // The void key and the refund id make a retry of this unit a replay at the provider. The cancellation's
        // decline is already out, so a failed return rolls back and faults; a replay from the error queue asks again.
        if (command.Answer is StartResult.Captured captured)
        {
            (Refund refund, RefundResult returned) = await ReturnAsync(provider, intent, captured, now, ct);

            if (returned is not RefundResult.Succeeded)
                throw new PaymentMismatchException(Fault(intent, captured, returned));

            refunds.Add(refund);
            refund.Succeed(intent.Channel, now);
        }
        else
        {
            await provider.VoidAsync(new VoidRequest(intent.Id.Key, undone), ct);
        }

        intent.RecordSettledReference(undone);
        UndoneAfterCancellation(log, order.Value, undone, null);

        return Result.Success(StartApplied.Recorded);
    }

    /// <summary>Asks for the money back under the order's one-step id, and hands back the refund to record.</summary>
    private static async Task<(Refund Refund, RefundResult Answer)> ReturnAsync(
        IPaymentProvider provider,
        PaymentIntent intent,
        StartResult.Captured taken,
        DateTimeOffset now,
        CancellationToken ct)
    {
        // One reason whatever the status, so a retry after a cancellation sends the body the first attempt sent.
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

    // Taken and not yet returned is for a person: a decline would tell the saga nothing was charged. ADR-258: a
    // refund only accepted is settled later, and the intent with it; the fault still says where the money is now.
    private static string Fault(PaymentIntent intent, StartResult.Captured taken, RefundResult returned)
    {
        string outcome = returned is RefundResult.Declined refused ? $"refused: {refused.Reason}" : "pending";
        return $"The {intent.Channel} channel took {intent.Amount} {intent.Currency} for {intent.Id} in one step " +
            $"as {taken.Reference}, and its return is {outcome}.";
    }
}
