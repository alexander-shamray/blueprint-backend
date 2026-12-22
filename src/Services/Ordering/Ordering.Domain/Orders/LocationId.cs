namespace Ordering.Domain.Orders;

/// <summary>Where a line is filled from, by the id Inventory gave the place; opaque here (ADR-358).</summary>
public readonly record struct LocationId(Guid Value)
{
    public override string ToString() => Value.ToString();
}
