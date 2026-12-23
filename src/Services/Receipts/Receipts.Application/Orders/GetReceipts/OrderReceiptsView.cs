namespace Receipts.Application.Orders.GetReceipts;

/// <summary>An order's receipts, the sale's first; none while the order owes none yet (ADR-366).</summary>
public sealed record OrderReceiptsView(Guid OrderId, IReadOnlyList<ReceiptView> Receipts);

/// <summary>One receipt as its customer reads it (ADR-366).</summary>
/// <param name="State"><c>pending</c>, <c>issued</c>, <c>refused</c> or <c>abandoned</c>.</param>
/// <param name="RefundId">The refund it is for, and null on a sale's.</param>
/// <param name="RefusalReason">For staff alone; a customer reads it as null.</param>
public sealed record ReceiptView(
    Guid ReceiptId,
    string Kind,
    string State,
    Guid? RefundId,
    decimal Amount,
    string Currency,
    DateTimeOffset DueAt,
    DateTimeOffset? IssuedAt,
    string? FiscalReference,
    string? VerificationUrl,
    string? VerificationCode,
    string? RefusalReason);
