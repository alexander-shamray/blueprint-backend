namespace Receipts.Application.Fiscal;

/// <summary>Why this service refuses a receipt itself, and puts it to no fiscal channel (ADR-363).</summary>
public static class ReceiptRefusals
{
    /// <summary>The sale's payments map to different fiscal channels, and a sale has one receipt.</summary>
    public const string PaymentsApart = "payments-on-two-fiscal-channels";

    /// <summary>The refund names a line, or more of one, than the order was packed with.</summary>
    public const string LineNotPacked = "refund-line-not-packed";
}
