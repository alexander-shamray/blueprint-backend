using Payments.Application.Orders;
using Payments.Domain.Intents;

namespace Payments.Application.Intents;

/// <summary>How an order's total is divided between its payments (ADR-372).</summary>
public static class PaymentShares
{
    /// <summary>What one payment takes of the total: each supplement its whole amount, the first the rest.</summary>
    /// <remarks>
    /// Below the supplements' sum the newest gives way first, as a refund after the capture does (ADR-372). What is
    /// above the first payment's hold is returned as it is, for the caller to refuse.
    /// </remarks>
    public static decimal Of(
        PaymentIntent payment,
        IReadOnlyList<PaymentIntent> payments,
        PaymentOrderRecord record,
        decimal total)
    {
        decimal left = Math.Max(total, 0m);

        foreach (PaymentIntent supplement in payments
            .Where(i => i.Id.IsSupplement && Counts(i) && record.Counts(i.Id))
            .OrderBy(i => i.Sequence))
        {
            decimal share = Math.Min(left, supplement.CapturedAmount ?? supplement.Amount);
            if (supplement.Id == payment.Id)
                return share;

            left -= share;
        }

        return payment.Id.IsSupplement ? 0m : left;
    }

    // Only money that is held, taken or due: a supplement nobody paid has no part of the total.
    private static bool Counts(PaymentIntent payment) =>
        payment.Status is
            PaymentIntentStatus.Authorised or PaymentIntentStatus.Captured or PaymentIntentStatus.OnDelivery;
}
