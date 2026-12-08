using Common.Contracts.Payments.V1;
using static Platform.IntegrationTests.Contracts.SampleValues;

namespace Platform.IntegrationTests.Contracts.Payments;

/// <summary>Payments' samples, and the one money-movement command it accepts (ADR-028).</summary>
internal sealed class PaymentsContracts : ContractContext
{
    public override string Service => "Payments";

    public override IReadOnlyDictionary<Type, Func<object>> Samples { get; } = new Dictionary<Type, Func<object>>
    {
        [typeof(PaymentAuthorised)] = () => new PaymentAuthorised
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Reference = "psp_ref_9f21",
            Amount = 999.98m,
            Currency = "EUR",
            OnDelivery = true
        },
        [typeof(PaymentDeclined)] = () => new PaymentDeclined
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Reason = "insufficient_funds"
        },
        [typeof(PaymentRefunded)] = () => new PaymentRefunded
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Reference = "psp_ref_9f21",
            Amount = 999.98m,
            Currency = "EUR",
            RefundId = Refund
        },
        [typeof(PaymentRefundFailed)] = () => new PaymentRefundFailed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            RefundId = Refund,
            Reason = "refund_window_closed"
        },
        [typeof(PaymentActionRequired)] = () => new PaymentActionRequired
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Kind = "redirect",
            ExpiresAt = Occurred.AddMinutes(15)
        },
        [typeof(PaymentReportedAfterCancellation)] = () => new PaymentReportedAfterCancellation
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Reference = "psp_ref_9f21"
        },
        [typeof(PaymentCaptured)] = () => new PaymentCaptured
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Reference = "psp_ref_9f21",
            Amount = 999.98m,
            Currency = "EUR"
        },
        [typeof(PaymentCaptureFailed)] = () => new PaymentCaptureFailed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Reason = "capture_expired"
        },
        [typeof(AuthorisePayment)] = () => new AuthorisePayment(Order, 999.98m, "EUR"),
        [typeof(CapturePayment)] = () => new CapturePayment(Order, 990.00m, "EUR"),
        [typeof(RefundPayment)] = () => new RefundPayment(Order, Refund, 120.50m, "EUR", "goods_returned")
    };

    public override string[] AdditiveMembers =>
    [
        // Absent means published before a channel could be collected on delivery, when every one was a hold.
        "Common.Contracts.Payments.V1.PaymentAuthorised.OnDelivery",

        // Absent means published before a refund had an id, when an order had one: a consumer keys it by the order.
        "Common.Contracts.Payments.V1.PaymentRefunded.RefundId"
    ];

    public override Type[] CommandRoots => [typeof(AuthorisePayment), typeof(CapturePayment), typeof(RefundPayment)];

    public override (Type Contract, string Member)[] ApprovedCommandMembers =>
    [
        (typeof(AuthorisePayment), "OrderId"),
        (typeof(AuthorisePayment), "Amount"),      // instruction, not authority
        (typeof(AuthorisePayment), "Currency"),    // the same
        (typeof(CapturePayment), "OrderId"),
        (typeof(CapturePayment), "Amount"),        // instruction, not authority
        (typeof(CapturePayment), "Currency"),      // the same
        (typeof(RefundPayment), "OrderId"),
        (typeof(RefundPayment), "RefundId"),       // the sender's own, and the refund's key at the provider
        (typeof(RefundPayment), "Amount"),         // instruction, not authority
        (typeof(RefundPayment), "Currency"),       // the same
        (typeof(RefundPayment), "Reason")          // an open code
    ];
}
