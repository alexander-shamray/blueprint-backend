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
            RefundId = Refund,
            Channel = "wallet",
            Lines = [new RefundedLine(Line, 1.25m, 120.50m)],
            Sequence = 2,
            EndedAttempt = 1
        },
        [typeof(PaymentRefundFailed)] = () => new PaymentRefundFailed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            RefundId = Refund,
            Reason = "refund_window_closed",
            Sequence = 2,
            EndedAttempt = 1
        },
        [typeof(PaymentActionRequired)] = () => new PaymentActionRequired
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Kind = "redirect",
            ExpiresAt = Occurred.AddMinutes(15),
            Sequence = 2,
            Attempt = 3
        },
        [typeof(PaymentAttemptEnded)] = () => new PaymentAttemptEnded
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Attempt = 2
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
            Currency = "EUR",
            Channel = "wallet",
            Sequence = 2,
            Returning = 120.50m
        },
        [typeof(PaymentCaptureFailed)] = () => new PaymentCaptureFailed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Reason = "capture_expired",
            Sequence = 2
        },
        [typeof(SupplementaryPaymentAuthorised)] = () => new SupplementaryPaymentAuthorised
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Sequence = 2,
            Reference = "psp_ref_9f21",
            Amount = 12.40m,
            Currency = "EUR",
            OnDelivery = true
        },
        [typeof(SupplementaryPaymentDeclined)] = () => new SupplementaryPaymentDeclined
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Sequence = 2,
            Reason = "insufficient_funds"
        },
        [typeof(AuthoriseSupplementaryPayment)] = () => new AuthoriseSupplementaryPayment(Order, 2, 12.40m, "EUR"),
        [typeof(AuthorisePayment)] = () => new AuthorisePayment(Order, 999.98m, "EUR") { Attempt = 2 },
        [typeof(EndPaymentAttempt)] = () => new EndPaymentAttempt(Order, 2),
        [typeof(CapturePayment)] = () => new CapturePayment(Order, 990.00m, "EUR"),
        [typeof(RefundPayment)] = () => new RefundPayment(Order, Refund, 120.50m, "EUR", "goods_returned")
        {
            Lines = [new RefundedLine(Line, 1.25m, 120.50m)],
            Sequence = 2
        },
        [typeof(RefundedLine)] = () => new RefundedLine(Line, 1.25m, 120.50m)
    };

    public override string[] AdditiveMembers =>
    [
        // Absent means published before a channel could be collected on delivery, when every one was a hold.
        "Common.Contracts.Payments.V1.PaymentAuthorised.OnDelivery",

        // Absent means published before a refund had an id, when an order had one: a consumer keys it by the order.
        "Common.Contracts.Payments.V1.PaymentRefunded.RefundId",

        // Absent means published before Payments named the channel: nobody can tell which it was.
        "Common.Contracts.Payments.V1.PaymentCaptured.Channel",
        "Common.Contracts.Payments.V1.PaymentRefunded.Channel",

        // Absent means nothing goes back at once with the capture, or the version before, which did not say.
        "Common.Contracts.Payments.V1.PaymentCaptured.Returning",

        // Absent means the sender named no line, whatever its version: the refund is by amount.
        "Common.Contracts.Payments.V1.PaymentRefunded.Lines",
        "Common.Contracts.Payments.V1.RefundPayment.Lines",

        // Absent means the order's first payment, which was its only one before supplements.
        "Common.Contracts.Payments.V1.PaymentActionRequired.Sequence",
        "Common.Contracts.Payments.V1.PaymentCaptured.Sequence",
        "Common.Contracts.Payments.V1.PaymentCaptureFailed.Sequence",
        "Common.Contracts.Payments.V1.PaymentRefunded.Sequence",
        "Common.Contracts.Payments.V1.PaymentRefundFailed.Sequence",
        "Common.Contracts.Payments.V1.RefundPayment.Sequence",

        // Absent means the order's first attempt, which was its only one before a repricing.
        "Common.Contracts.Payments.V1.AuthorisePayment.Attempt",
        "Common.Contracts.Payments.V1.PaymentActionRequired.Attempt",

        // Absent means the refund is of the order's own payment, or comes from a version before that could not say.
        "Common.Contracts.Payments.V1.PaymentRefunded.EndedAttempt",
        "Common.Contracts.Payments.V1.PaymentRefundFailed.EndedAttempt"
    ];

    public override Type[] CommandRoots =>
    [
        typeof(AuthorisePayment),
        typeof(AuthoriseSupplementaryPayment),
        typeof(CapturePayment),
        typeof(EndPaymentAttempt),
        typeof(RefundPayment)
    ];

    public override Type[] JudgedPayloads => [typeof(RefundedLine)];   // RefundPayment reaches it

    public override (Type Contract, string Member)[] ApprovedCommandMembers =>
    [
        (typeof(AuthorisePayment), "OrderId"),
        (typeof(AuthorisePayment), "Amount"),      // instruction, not authority
        (typeof(AuthorisePayment), "Currency"),    // the same
        (typeof(AuthorisePayment), "Attempt"),     // which payment, never whose
        (typeof(EndPaymentAttempt), "OrderId"),
        (typeof(EndPaymentAttempt), "Attempt"),    // which payment, never whose
        (typeof(AuthoriseSupplementaryPayment), "OrderId"),
        (typeof(AuthoriseSupplementaryPayment), "Sequence"),   // which payment, never whose
        (typeof(AuthoriseSupplementaryPayment), "Amount"),     // instruction, not authority
        (typeof(AuthoriseSupplementaryPayment), "Currency"),   // the same
        (typeof(CapturePayment), "OrderId"),
        (typeof(CapturePayment), "Amount"),        // instruction, not authority
        (typeof(CapturePayment), "Currency"),      // the same
        (typeof(RefundPayment), "OrderId"),
        (typeof(RefundPayment), "RefundId"),       // the sender's own, and the refund's key at the provider
        (typeof(RefundPayment), "Amount"),         // instruction, not authority
        (typeof(RefundPayment), "Currency"),       // the same
        (typeof(RefundPayment), "Reason"),         // an open code
        (typeof(RefundPayment), "Lines"),          // what the money is for, passed on and never acted on
        (typeof(RefundPayment), "Sequence"),       // which payment, never whose
        (typeof(RefundedLine), "LineId"),
        (typeof(RefundedLine), "Quantity"),
        (typeof(RefundedLine), "Amount")
    ];
}
