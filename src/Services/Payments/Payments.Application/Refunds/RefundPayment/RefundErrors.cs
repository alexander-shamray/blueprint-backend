using Common.Application;

namespace Payments.Application.Refunds.RefundPayment;

/// <summary>The stable codes a refund is refused with before any provider is asked for one (ADR-258).</summary>
public static class RefundErrors
{
    public static readonly Error NothingCaptured = Error.Rule(
        "payment.refund.nothing_captured",
        "The order has no captured payment to refund.");

    public static readonly Error AboveRefundable = Error.Rule(
        "payment.refund.above_refundable",
        "A refund returns at most what was captured, less every refund made or on its way.");

    public static readonly Error CurrencyMismatch = Error.Rule(
        "payment.refund.currency_mismatch",
        "A refund is in the currency the payment was taken in.");

    public static readonly Error PartialUnsupported = Error.Rule(
        "payment.refund.partial_unsupported",
        "The payment's channel returns only the whole amount it took.");

    /// <summary>The id names a refund that is not this one: another's, a void, or one this service reserves.</summary>
    public static readonly Error IdInUse = Error.Rule(
        "payment.refund.id_in_use",
        "The refund id already names another refund.");
}
