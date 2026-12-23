using System.Globalization;
using Common.Domain;
using Payments.Domain.Orders;

namespace Payments.Domain.Intents;

/// <summary>One payment of an order: sequence zero is the first, and each supplement the next (ADR-372).</summary>
public readonly record struct PaymentIntentId
{
    public PaymentIntentId(OrderId order, int sequence)
    {
        if (sequence < 0)
            throw new DomainException("A payment's sequence is zero or more.");

        Order = order;
        Sequence = sequence;
    }

    public OrderId Order { get; }

    public int Sequence { get; }

    public bool IsSupplement => Sequence > 0;

    public static PaymentIntentId First(OrderId order) => new(order, 0);

    /// <summary>What a provider's idempotency keys are built on: the bare order for its first payment, as every key
    /// issued before supplements was (ADR-372).</summary>
    public string Key =>
        IsSupplement
            ? string.Create(CultureInfo.InvariantCulture, $"{Order.Value}-{Sequence}")
            : Order.Value.ToString();

    public override string ToString() => Key;
}
