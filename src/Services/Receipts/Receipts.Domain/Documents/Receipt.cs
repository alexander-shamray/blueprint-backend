using Common.Domain;
using Receipts.Domain.Orders;

namespace Receipts.Domain.Documents;

/// <summary>A receipt that is due, for a sale or for one refund of it (ADR-354).</summary>
/// <remarks>An entity and no root (§6.3): its <see cref="OrderRecord"/> alone makes one due.</remarks>
public sealed class Receipt : Entity<ReceiptId>
{
    public OrderId Order { get; private set; }
    public ReceiptKind Kind { get; private set; }

    /// <summary>The refund it is for, and null on a sale's.</summary>
    public Guid? RefundId { get; private set; }

    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "";
    public ReceiptState State { get; private set; }
    public DateTimeOffset DueAt { get; private set; }

    private Receipt() { }

    internal static Receipt ForSale(OrderId order, decimal total, string currency, DateTimeOffset now) =>
        new()
        {
            Id = ReceiptId.New(),
            Order = order,
            Kind = ReceiptKind.Sale,
            Amount = total,
            Currency = currency,
            State = ReceiptState.Pending,
            DueAt = now
        };

    internal static Receipt ForRefund(OrderId order, Refund refund, DateTimeOffset now) =>
        new()
        {
            Id = ReceiptId.New(),
            Order = order,
            Kind = ReceiptKind.Refund,
            RefundId = refund.Id,
            Amount = refund.Amount,
            Currency = refund.Currency,
            State = ReceiptState.Pending,
            DueAt = now
        };
}
