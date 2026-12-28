using System.Globalization;
using Common.Domain;
using Payments.Domain.Orders;

namespace Payments.Domain.Intents;

/// <summary>One payment of an order: sequence zero is the first, and each supplement the next (ADR-372).</summary>
/// <remarks>A later attempt at the first payment counts below zero, apart from ADR-372's supplements: attempt n is
/// sequence 1 - n.</remarks>
public readonly record struct PaymentIntentId
{
    public PaymentIntentId(OrderId order, int sequence)
    {
        Order = order;
        Sequence = sequence;
    }

    public OrderId Order { get; }

    public int Sequence { get; }

    public bool IsSupplement => Sequence > 0;

    /// <summary>Which attempt at the order's first payment this is; a supplement is of attempt one.</summary>
    public int Attempt => IsSupplement ? 1 : 1 - Sequence;

    public static PaymentIntentId First(OrderId order, int attempt = 1)
    {
        if (attempt < 1)
            throw new DomainException("A payment's attempt is one or more.");

        return new(order, 1 - attempt);
    }

    /// <summary>What a provider's idempotency keys are built on: the bare order for its first attempt, as every key
    /// issued before supplements was (ADR-372).</summary>
    public string Key =>
        Sequence switch
        {
            0 => Order.Value.ToString(),
            > 0 => string.Create(CultureInfo.InvariantCulture, $"{Order.Value}-{Sequence}"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{Order.Value}-a{Attempt}")
        };

    public override string ToString() => Key;
}
