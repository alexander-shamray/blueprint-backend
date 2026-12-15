namespace Receipts.Domain.Documents;

/// <summary>The widths of what a fiscal channel answers, which its protocol states as well (ADR-357).</summary>
public static class ReceiptLimits
{
    public const int MaxFiscalReferenceLength = 100;

    public const int MaxVerificationLength = 1000;
}
