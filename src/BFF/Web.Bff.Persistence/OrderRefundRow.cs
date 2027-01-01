// Removed with: Ordering
namespace Web.Bff.Persistence;

/// <summary>One refund of an order, keyed by the refund's id so each is counted once (ADR-258).</summary>
/// <remarks>ADR-258: a message of the version before names no refund, and is kept under its order's id.</remarks>
public sealed class OrderRefundRow
{
    public Guid OrderId { get; private set; }

    public Guid RefundId { get; private set; }

    public decimal Amount { get; private set; }

    public DateTimeOffset RefundedAt { get; private set; }
}
