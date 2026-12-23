using Payments.Domain.Intents;

namespace Payments.Domain.Refunds;

/// <summary>The write side of an order's refunds; every caller holds the order's lock (ADR-258).</summary>
public interface IRefundRepository
{
    /// <summary>The refund under an id, whichever order it is of: a caller's id may be another order's.</summary>
    Task<Refund?> GetAsync(RefundId id, CancellationToken ct);

    /// <summary>Every row of the payment, its void included, tracked so a settlement is saved.</summary>
    Task<IReadOnlyList<Refund>> ListAsync(PaymentIntentId payment, CancellationToken ct);

    void Add(Refund refund);
}
