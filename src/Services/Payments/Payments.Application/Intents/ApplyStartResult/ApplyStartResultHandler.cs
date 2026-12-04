using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Application.Intents.ApplyStartResult;

/// <summary>Applies the provider's answer to Start under the order's lock, by the intent's status (ADR-235).</summary>
/// <remarks>
/// The order may have been cancelled while the provider was asked. The cancellation raised the verdict
/// (ADR-049), so an answer found then is undone at the provider and raises nothing.
/// </remarks>
public sealed class ApplyStartResultHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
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
            "Order {OrderId} was cancelled while its provider was asked; payment {Reference} was undone.");

    public async Task<Result> HandleAsync(ApplyStartResultCommand command, CancellationToken ct)
    {
        OrderId order = new(command.OrderId);

        // First, and held to commit, so a cancellation and this answer are applied one after the other (ADR-049).
        await orders.LockAsync(order, ct);

        PaymentIntent intent = await intents.GetAsync(order, ct)
            ?? throw new InvariantViolationException($"An answer to Start arrived for {order}, which has no intent.");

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
                    if (intent.RequireAction(waiting.Reference, action))
                        AwaitingCustomer(log, order.Value, waiting.Reference, null);
                    break;

                // ADR-234: nothing here can yet refund a cancelled order, so money taken in one step goes back.
                case StartResult.Captured taken:
                    await ReturnAsync(provider, intent, taken, ct);
                    intent.Decline(DeclineReasons.OneStepUnsupported, now);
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

        if (undone is null)
            return Result.Success();

        // The void key and the refund id make a retry of this unit a replay at the provider.
        if (command.Answer is StartResult.Captured captured)
            await ReturnAsync(provider, intent, captured, ct);
        else
            await provider.VoidAsync(new VoidRequest(order.Value, undone), ct);

        intent.RecordSettledReference(undone);
        UndoneAfterCancellation(log, order.Value, undone, null);

        return Result.Success();
    }

    private static async Task ReturnAsync(
        IPaymentProvider provider,
        PaymentIntent intent,
        StartResult.Captured taken,
        CancellationToken ct)
    {
        // One reason whatever the status, so a retry after a cancellation sends the body the first attempt sent.
        RefundResult returned = await provider.RefundAsync(
            new RefundRequest(
                RefundRequest.OneStepRefundId(intent.Id.Value),
                taken.Reference,
                intent.Amount,
                intent.Currency,
                DeclineReasons.OneStepUnsupported),
            ct);

        // Taken and not yet returned is for a person: a decline would tell the saga nothing was charged, and
        // nothing here would learn that an accepted refund later failed.
        if (returned is not RefundResult.Succeeded)
        {
            string outcome = returned is RefundResult.Declined refused ? $"refused: {refused.Reason}" : "pending";
            throw new PaymentMismatchException(
                $"The {intent.Channel} channel took {intent.Amount} {intent.Currency} for {intent.Id} in one step " +
                $"as {taken.Reference}, and its return is {outcome}.");
        }
    }
}
