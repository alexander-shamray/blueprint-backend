using Payments.Application.Provider;
using Payments.Application.Refunds;
using Payments.Domain.Intents;
using Payments.Domain.Refunds;

namespace Payments.Application.Intents;

/// <summary>Ends a payment nobody wants any more: its order was cancelled, or its proposal closed (ADR-372).</summary>
/// <remarks>The caller holds the order's lock (ADR-049), and asks for the refund this saves once its unit commits. A
/// redelivery changes nothing, and a retried unit replays its void under the same key.</remarks>
internal static class PaymentEnding
{
    public static async Task EndAsync(
        PaymentIntent payment,
        string cause,
        IRefundRepository refunds,
        IPaymentChannels channels,
        DateTimeOffset now,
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
            SaveReturn(payment, held, cause, refunds, now);
            return;
        }

        // A redelivery finds the void's row, which a payment has one of.
        if (held.Any(r => r.Kind == RefundKind.Void))
            return;

        // The void key makes a retry of this unit a replay at the provider, not a second void.
        await channels.For(payment.Channel).VoidAsync(new VoidRequest(payment.Id.Key, payment.Reference!), ct);
        refunds.Add(Refund.Voided(payment, now, cause));
    }

    /// <summary>Saves what is left of a captured payment as one more refund of it (ADR-258), which a later unit asks
    /// its provider for (ADR-406).</summary>
    private static void SaveReturn(
        PaymentIntent captured,
        IReadOnlyList<Refund> held,
        string cause,
        IRefundRepository refunds,
        DateTimeOffset now)
    {
        // Its own id, the same on every delivery: a redelivery finds the row, whatever was refunded since.
        RefundId id = new(RefundIds.Cancellation(captured.Id, captured.RefundIdKey));

        // Less what an operator's refunds returned or have on their way, which is not returned twice.
        decimal owed = Refund.Refundable(captured, held);

        if (owed <= 0m || held.Any(r => r.Id == id))
            return;

        refunds.Add(Refund.Requested(
            id,
            captured.Id,
            captured.Reference!,
            owed,
            captured.Currency,
            cause,
            now,
            awaitsAnswer: true));
    }
}
