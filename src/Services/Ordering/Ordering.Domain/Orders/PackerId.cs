namespace Ordering.Domain.Orders;

/// <summary>Whoever holds an order's packing claim, by the subject their token carries (ADR-330).</summary>
/// <remarks>No <c>New()</c>, for <see cref="CustomerId"/>'s reason.</remarks>
public readonly record struct PackerId(Guid Value)
{
    public override string ToString() => Value.ToString();
}
