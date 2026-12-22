namespace Receipts.Domain.Documents;

/// <summary>The widths of a fiscal channel's name, and of what one answers, which its protocol states (ADR-357).
/// </summary>
public static class ReceiptLimits
{
    public const int MaxFiscalReferenceLength = 100;

    public const int MaxVerificationLength = 1000;

    public const int MaxFiscalChannelNameLength = 64;
}
