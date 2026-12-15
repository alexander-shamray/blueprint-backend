using Receipts.Domain.Documents;
using Receipts.Domain.Orders;

namespace Receipts.Application.Fiscal;

/// <summary>One receipt put to the fiscal channel, stated from this service's own copy of the order.</summary>
/// <param name="SaleReference">What the sale's receipt was issued under; null on the sale's own.</param>
/// <param name="Content">Every line and charge, or null for a refund of less, which is by amount (ADR-357).</param>
public sealed record FiscalRequest(Receipt Receipt, string? SaleReference, PackedContent? Content)
{
    public string IdempotencyKey => $"receipt:{Receipt.Id}";
}
