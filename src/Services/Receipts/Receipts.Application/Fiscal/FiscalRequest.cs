using Receipts.Domain.Documents;
using Receipts.Domain.Orders;

namespace Receipts.Application.Fiscal;

/// <summary>One receipt put to the fiscal channel, stated from this service's own copy of the order.</summary>
/// <param name="SaleReference">What the sale's receipt was issued under; null on the sale's own.</param>
/// <param name="Content">Every line and charge, or null for a refund of less (ADR-357).</param>
/// <param name="Returned">The lines a refund of less is for; none, and it is by amount (ADR-363).</param>
public sealed record FiscalRequest(
    Receipt Receipt,
    string? SaleReference,
    PackedContent? Content,
    IReadOnlyList<ReturnedLine> Returned)
{
    public string IdempotencyKey => $"receipt:{Receipt.Id}";
}
