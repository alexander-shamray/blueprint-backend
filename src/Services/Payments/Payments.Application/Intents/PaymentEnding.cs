using Microsoft.Extensions.Logging;
using Payments.Application.Provider;
using Payments.Application.Refunds;
using Payments.Domain.Intents;
using Payments.Domain.Refunds;

namespace Payments.Application.Intents;

/// <summary>Ends a payment nobody wants any more: its order was cancelled, or its proposal closed (ADR-372).</summary>
/// <remarks>The caller holds the order's lock (ADR-049). A redelivery changes nothing, and a retried unit replays the
/// provider's answer under the same key.</remarks>
internal static class PaymentEnding
{
    // An error: money is not going back, which is a person's; the review says so too (ADR-258).
    private static readonly Action<ILogger, PaymentIntentId, string, string, string, Exception?> NotReturned =
        LoggerMessage.Define<PaymentIntentId, string, string, string>(
            LogLevel.Error,
            new EventId(1, nameof(NotReturned)),
            "Order payment {Payment}, {Reference}, was ended as {Cause} after its capture, and the refund was " +
            "refused: {Reason}.");

    public static async Task EndAsync(
        PaymentIntent payment,
        string cause,
        IRefundRepository refunds,
        IPaymentChannels channels,
        DateTimeOffset now,
        ILogger log,
        CancellationToken ct)
    {
        // ADR-235: a payment still pending is ended here, and its decline is the verdict its sender waits on. With
        // no reference the provider is being asked at this moment, and its answer finds the intent cancelled.
        if (payment.Status == PaymentIntentStatus.Pending)
        {
            if (payment.Reference is not null)
                await channels.For(payment.Channel).VoidAsync(new VoidRequest(payment.Id.Key, payment.Reference), ct);

            payment.Cancel(now, cause);
            return;
        }

        // ADR-246: an unreturned intent is not Pending, so money taken and not returned is never declined here.
        if (payment.Status is not (PaymentIntentStatus.Authorised or PaymentIntentStatus.Captured))
            return;

        IReadOnlyList<Refund> held = await refunds.ListAsync(payment.Id, ct);

        if (payment.Status == PaymentIntentStatus.Captured)
        {
            await ReturnAsync(payment, held, cause, refunds, channels, now, log, ct);
            return;
        }

        // A redelivery finds the void's row, which a payment has one of.
        if (held.Any(r => r.Kind == RefundKind.Void))
            return;

        // The void key makes a retry of this unit a replay at the provider, not a second void.
        await channels.For(payment.Channel).VoidAsync(new VoidRequest(payment.Id.Key, payment.Reference!), ct);
        refunds.Add(Refund.Voided(payment, now, cause));
    }

    /// <summary>Refunds what is left of a captured payment, as one more refund of it (ADR-258).</summary>
    private static async Task ReturnAsync(
        PaymentIntent captured,
        IReadOnlyList<Refund> held,
        string cause,
        IRefundRepository refunds,
        IPaymentChannels channels,
        DateTimeOffset now,
        ILogger log,
        CancellationToken ct)
    {
        // Its own id, the same on every retry: a redelivery finds the row, a retried unit replays the refund.
        RefundId id = new(RefundIds.Cancellation(captured.Id, captured.RefundIdKey));

        // Less what an operator's refunds returned or have on their way, which is not returned twice.
        decimal owed = Refund.Refundable(captured, held);

        if (owed <= 0m || held.Any(r => r.Id == id))
            return;

        Refund refund = Refund.Requested(
            id, captured.Id, captured.Reference!, owed, captured.Currency, cause, now);

        RefundResult returned = await channels.For(captured.Channel).RefundAsync(
            new RefundRequest(id.Value, refund.Reference, owed, captured.Currency, cause),
            ct);

        // Accepted is a row a notification or a check settles; declined is a failed one, and a review.
        refunds.Add(refund);
        RefundAnswers.Record(refund, returned, captured, now);

        if (refund.Status == RefundStatus.Failed)
            NotReturned(log, captured.Id, refund.Reference, cause, refund.FailureReason!, null);
    }
}
