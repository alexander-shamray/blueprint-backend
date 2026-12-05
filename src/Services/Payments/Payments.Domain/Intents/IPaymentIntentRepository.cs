using Payments.Domain.Orders;

namespace Payments.Domain.Intents;

/// <summary>The authorise path's write side: one lookup and one staged add.</summary>
public interface IPaymentIntentRepository
{
    Task<PaymentIntent?> GetAsync(OrderId id, CancellationToken ct);

    /// <summary>The order whose intent a channel knows by this reference (ADR-241); no intent is tracked.</summary>
    Task<OrderId?> FindOrderAsync(string channel, string reference, CancellationToken ct);

    void Add(PaymentIntent intent);
}
