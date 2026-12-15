namespace Receipts.Domain.Documents;

/// <summary>What one payment took for the sale, or gave back in the refund, that a receipt is for.</summary>
public sealed record ReceiptPayment(string Reference, decimal Amount);
