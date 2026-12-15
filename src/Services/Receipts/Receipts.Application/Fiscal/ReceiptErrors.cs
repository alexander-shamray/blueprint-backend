using Common.Application;

namespace Receipts.Application.Fiscal;

/// <summary>Every <see cref="Error"/> is constructed here, so <c>Code</c> stays closed (§10.5).</summary>
public static class ReceiptErrors
{
    public static readonly Error NotLeased =
        Error.Rule("receipt.not_leased", "The receipt has ended, or a later pass has taken it.");
}
