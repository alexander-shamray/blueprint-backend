using Common.Domain;
using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>What a charge is for, an <see cref="OpenCode"/>, and its identity within its order (ADR-339).</summary>
public readonly record struct ChargeKind
{
    public static readonly ChargeKind Delivery = Of("delivery");

    /// <summary>What the customer adds at checkout, in an amount of their own.</summary>
    public static readonly ChargeKind Tip = Of("tip");

    public string Value { get; }

    private ChargeKind(string value) => Value = value;

    public static ChargeKind Of(string value) =>
        OpenCode.Is(value)
            ? new ChargeKind(value)
            : throw new DomainException("A charge's kind is lower-case ASCII letters, digits and hyphens.");

    public override string ToString() => Value;
}
