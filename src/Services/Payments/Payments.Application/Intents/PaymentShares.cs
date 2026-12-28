using Payments.Application.Orders;
using Payments.Domain.Intents;
using Payments.Domain.Refunds;

namespace Payments.Application.Intents;

/// <summary>How an order's total is divided between its payments (ADR-372).</summary>
public static class PaymentShares
{
    /// <summary>What one payment takes: a supplement what an amendment left of it, the first the rest, and an ended
    /// attempt nothing.</summary>
    /// <remarks>
    /// Below the supplements' sum the newest gives way first, as a refund after the capture does (ADR-372). What is
    /// above the first payment's hold is for the caller to refuse, but what a supplement gave back never is.
    /// </remarks>
    public static async Task<decimal> OfAsync(
        PaymentIntent payment,
        IReadOnlyList<PaymentIntent> payments,
        PaymentOrderRecord record,
        decimal total,
        IRefundRepository refunds,
        CancellationToken ct)
    {
        Dictionary<int, decimal> returned = [];

        foreach (PaymentIntent taken in payments
            .Where(i => i.Id.IsSupplement && i.Status == PaymentIntentStatus.Captured && record.Counts(i.Id)))
        {
            returned[taken.Sequence] = Amended(await refunds.ListAsync(taken.Id, ct));
        }

        return Of(payment, payments, record, total, returned);
    }

    private static decimal Of(
        PaymentIntent payment,
        IReadOnlyList<PaymentIntent> payments,
        PaymentOrderRecord record,
        decimal total,
        Dictionary<int, decimal> returned)
    {
        decimal left = Math.Max(total, 0m);
        decimal leftByWhole = left;

        foreach (PaymentIntent supplement in payments
            .Where(i => i.Id.IsSupplement && Counts(i) && record.Counts(i.Id))
            .OrderBy(i => i.Sequence))
        {
            decimal whole = supplement.CapturedAmount ?? supplement.Amount;
            decimal share = Math.Min(left, whole - returned.GetValueOrDefault(supplement.Sequence));
            if (supplement.Id == payment.Id)
                return share;

            left -= share;
            leftByWhole -= whole;
        }

        // What was returned raises the first no further than its hold, or its whole capture would be refused.
        return payment.Id.IsSupplement || payment.IsEndedAttempt
            ? 0m
            : Math.Max(leftByWhole, Math.Min(left, payment.Amount));
    }

    // Only an amendment's: any other refund leaves the total as it was, and the first payment must not retake it.
    private static decimal Amended(IEnumerable<Refund> refunds) =>
        refunds
            .Where(r => r is { Kind: RefundKind.Refund, Status: not RefundStatus.Failed })
            .Where(r => r.Reason == DeclineReasons.OrderAmended)
            .Sum(r => r.Amount);

    // Only money that is held, taken or due: a supplement nobody paid has no part of the total.
    private static bool Counts(PaymentIntent payment) =>
        payment.Status is
            PaymentIntentStatus.Authorised or PaymentIntentStatus.Captured or PaymentIntentStatus.OnDelivery;
}
