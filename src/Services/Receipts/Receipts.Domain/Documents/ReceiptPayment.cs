namespace Receipts.Domain.Documents;

/// <summary>What one payment took for the sale, or gave back in the refund, that a receipt is for.</summary>
/// <param name="Channel">The payment channel's name; null where no event stated one (ADR-361).</param>
public sealed record ReceiptPayment(string Reference, decimal Amount, string? Channel = null);
