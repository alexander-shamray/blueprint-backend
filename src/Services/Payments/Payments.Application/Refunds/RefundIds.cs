using Payments.Application.Provider;
using Payments.Domain.Intents;

namespace Payments.Application.Refunds;

/// <summary>The ids of the refunds this service makes by itself, for any payment of an order (ADR-372).</summary>
/// <remarks>
/// The first attempt keeps the ids its order gave it. Every other payment's are made of its own secret, so no caller
/// can work one out and none has to be reserved (ADR-325).
/// </remarks>
public static class RefundIds
{
    public static Guid OneStep(PaymentIntentId payment, Guid refundIdKey) =>
        payment.Sequence == 0
            ? RefundRequest.OneStepRefundId(payment.Order.Value)
            : RefundRequest.Keyed(refundIdKey, "one-step"u8);

    public static Guid Late(PaymentIntentId payment, Guid refundIdKey) =>
        payment.Sequence == 0
            ? RefundRequest.LateRefundId(payment.Order.Value)
            : RefundRequest.Keyed(refundIdKey, "late-payment"u8);

    public static Guid Cancellation(PaymentIntentId payment, Guid refundIdKey) =>
        payment.Sequence == 0
            ? RefundRequest.CancellationRefundId(payment.Order.Value)
            : RefundRequest.Keyed(refundIdKey, "cancelled"u8);
}
