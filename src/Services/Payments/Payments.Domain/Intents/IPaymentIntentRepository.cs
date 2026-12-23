using Payments.Domain.Orders;

namespace Payments.Domain.Intents;

/// <summary>The authorise path's write side: one lookup and one staged add.</summary>
public interface IPaymentIntentRepository
{
    Task<PaymentIntent?> GetAsync(PaymentIntentId id, CancellationToken ct);

    /// <summary>Every payment of the order, its first ahead of its supplements (ADR-372).</summary>
    Task<IReadOnlyList<PaymentIntent>> ListAsync(OrderId order, CancellationToken ct);

    /// <summary>The payment a channel knows by this reference (ADR-241); no intent is tracked.</summary>
    Task<PaymentIntentId?> FindAsync(string channel, string reference, CancellationToken ct);

    void Add(PaymentIntent intent);
}
