using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;

namespace Payments.Application.Orders.RecordOrderCancelled;

/// <summary>Records the cancellation, and ends, voids or refunds the order's payment (§3.2, §9.6).</summary>
/// <remarks>
/// The stamp goes first and holds its lock to commit, so an <c>AuthorisePayment</c> for the order sees it or is
/// voided by it (ADR-049), and a capture sees it or is refunded by it (ADR-257).
/// </remarks>
public sealed class RecordOrderCancelledHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IRefundRepository refunds,
    IPaymentChannels channels,
    TimeProvider clock,
    ILogger<RecordOrderCancelledHandler> log)
    : ICommandHandler<RecordOrderCancelledCommand, Result>
{
    // An error: taken money whose return nothing here settles is a person's until refunds are (ADR-257).
    private static readonly Action<ILogger, Guid, string, string, Exception?> NotReturned =
        LoggerMessage.Define<Guid, string, string>(
            LogLevel.Error,
            new EventId(1, nameof(NotReturned)),
            "Order {OrderId} was cancelled after its payment {Reference} was captured, and the refund is {Outcome}.");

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
        if (intent is not { Status: PaymentIntentStatus.Authorised or PaymentIntentStatus.Captured } ||
            await refunds.ExistsAsync(order, ct))
        {
            return Result.Success();
        }

        if (intent.Status == PaymentIntentStatus.Captured)
            return await ReturnAsync(intent, ct);

        // The void key makes a retry of this unit a replay at the provider, not a second void.
        await channels.For(intent.Channel).VoidAsync(new VoidRequest(order.Value, intent.Reference!), ct);
        refunds.Add(Refund.Voided(intent, clock.GetUtcNow()));

        return Result.Success();
    }

    /// <summary>Refunds what a captured payment took, and records it where the provider returned it at once.</summary>
    private async Task<Result> ReturnAsync(PaymentIntent captured, CancellationToken ct)
    {
        // Its own id, the same on every retry, so a retried unit replays the refund and never makes a second.
        RefundResult returned = await channels.For(captured.Channel).RefundAsync(
            new RefundRequest(
                RefundRequest.CancellationRefundId(captured.Id.Value),
                captured.Reference!,
                captured.CapturedAmount!.Value,
                captured.Currency,
                DeclineReasons.OrderCancelled),
            ct);

        if (returned is RefundResult.Succeeded)
        {
            refunds.Add(Refund.Returned(captured, clock.GetUtcNow()));
            return Result.Success();
        }

        // ADR-257: nothing settles an accepted refund or reads a refused one yet, so no row says the money is
        // back and no PaymentRefunded is published; the message is done, and the line is for a person.
        string outcome = returned is RefundResult.Declined refused ? $"refused: {refused.Reason}" : "pending";
        NotReturned(log, captured.Id.Value, captured.Reference!, outcome, null);

        return Result.Success();
    }
}
