using Common.Application;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;

namespace Payments.Application.Orders.RecordOrderCancelled;

/// <summary>Records the cancellation, and voids an authorisation or ends a pending payment (§3.2, §9.6).</summary>
/// <remarks>
/// The stamp goes first and holds its lock to commit, so an <c>AuthorisePayment</c> for the order sees it or is
/// voided by it (ADR-049).
/// </remarks>
public sealed class RecordOrderCancelledHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IRefundRepository refunds,
    IPaymentChannels channels,
    TimeProvider clock)
    : ICommandHandler<RecordOrderCancelledCommand, Result>
{
    public async Task<Result> HandleAsync(RecordOrderCancelledCommand command, CancellationToken ct)
    {
        OrderId order = new(command.OrderId);

        await orders.RecordCancelledAsync(order, command.CancelledAt, ct);

        PaymentIntent? intent = await intents.GetAsync(order, ct);

        // ADR-235: a payment still pending is ended here, and its decline is the verdict the saga waits on. With
        // no reference the provider is being asked at this moment, and its answer finds the intent cancelled.
        if (intent is { Status: PaymentIntentStatus.Pending })
        {
            if (intent.Reference is not null)
                await channels.For(intent.Channel).VoidAsync(new VoidRequest(order.Value, intent.Reference), ct);

            intent.Cancel(clock.GetUtcNow());
            return Result.Success();
        }

        // ADR-246: an unreturned intent is not Pending, so money taken and not returned is never declined here.
        if (intent is not { Status: PaymentIntentStatus.Authorised } || await refunds.ExistsAsync(order, ct))
            return Result.Success();

        // The void key makes a retry of this unit a replay at the provider, not a second void.
        await channels.For(intent.Channel).VoidAsync(new VoidRequest(order.Value, intent.Reference!), ct);
        refunds.Add(Refund.Voided(intent, clock.GetUtcNow()));

        return Result.Success();
    }
}
