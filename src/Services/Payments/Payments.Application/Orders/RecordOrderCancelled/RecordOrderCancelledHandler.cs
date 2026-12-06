using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Provider;
using Payments.Application.Refunds;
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
    // An error: a cancelled order's money is not going back, which is a person's; the review says so too (ADR-258).
    private static readonly Action<ILogger, Guid, string, string, Exception?> NotReturned =
        LoggerMessage.Define<Guid, string, string>(
            LogLevel.Error,
            new EventId(1, nameof(NotReturned)),
            "Order {OrderId} was cancelled after its payment {Reference} was captured, and the refund was refused: " +
            "{Reason}.");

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
        if (intent is not { Status: PaymentIntentStatus.Authorised or PaymentIntentStatus.Captured })
            return Result.Success();

        IReadOnlyList<Refund> held = await refunds.ListAsync(order, ct);

        if (intent.Status == PaymentIntentStatus.Captured)
            return await ReturnAsync(intent, held, ct);

        // A redelivery finds the void's row, which an order has one of.
        if (held.Any(r => r.Kind == RefundKind.Void))
            return Result.Success();

        // The void key makes a retry of this unit a replay at the provider, not a second void.
        await channels.For(intent.Channel).VoidAsync(new VoidRequest(order.Value, intent.Reference!), ct);
        refunds.Add(Refund.Voided(intent, clock.GetUtcNow()));

        return Result.Success();
    }

    /// <summary>Refunds what is left of a captured payment's money, as one more refund of the order (ADR-258).</summary>
    private async Task<Result> ReturnAsync(PaymentIntent captured, IReadOnlyList<Refund> held, CancellationToken ct)
    {
        // Its own id, the same on every retry: a redelivery finds the row, a retried unit replays the refund.
        RefundId id = new(RefundRequest.CancellationRefundId(captured.Id.Value));

        // Less what an operator's refunds returned or have on their way, which is not returned twice.
        decimal owed = Refund.Refundable(captured, held);

        if (owed <= 0m || held.Any(r => r.Id == id))
            return Result.Success();

        DateTimeOffset now = clock.GetUtcNow();
        Refund refund = Refund.Requested(
            id,
            captured.Id,
            captured.Reference!,
            owed,
            captured.Currency,
            DeclineReasons.OrderCancelled,
            now);

        RefundResult returned = await channels.For(captured.Channel).RefundAsync(
            new RefundRequest(id.Value, refund.Reference, owed, captured.Currency, DeclineReasons.OrderCancelled),
            ct);

        // Accepted is a row a notification or a check settles; declined is a failed one, and a review.
        refunds.Add(refund);
        RefundAnswers.Record(refund, returned, captured, now);

        if (refund.Status == RefundStatus.Failed)
            NotReturned(log, captured.Id.Value, refund.Reference, refund.FailureReason!, null);

        return Result.Success();
    }
}
