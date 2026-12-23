using Payments.Application.Provider;
using Payments.Domain.Intents;

namespace Payments.Application.Refunds;

/// <summary>The ids of the refunds this service makes by itself, for any payment of an order (ADR-372).</summary>
/// <remarks>
/// The first payment keeps the ids its order gave it. A supplement's are made of its own secret, so no caller can
/// work one out and none has to be reserved (ADR-325).
/// </remarks>
public static class RefundIds
{
    public static Guid OneStep(PaymentIntentId payment, Guid refundIdKey) =>
        payment.IsSupplement
            ? RefundRequest.Keyed(refundIdKey, "one-step"u8)
            : RefundRequest.OneStepRefundId(payment.Order.Value);

    public static Guid Late(PaymentIntentId payment, Guid refundIdKey) =>
        payment.IsSupplement
            ? RefundRequest.Keyed(refundIdKey, "late-payment"u8)
            : RefundRequest.LateRefundId(payment.Order.Value);

    public static Guid Cancellation(PaymentIntentId payment, Guid refundIdKey) =>
        payment.IsSupplement
            ? RefundRequest.Keyed(refundIdKey, "cancelled"u8)
            : RefundRequest.CancellationRefundId(payment.Order.Value);
}
