namespace Inventory.Domain.Locations;

/// <summary>§5.2's typed identifier, so a location's id cannot be passed where a product's is asked.</summary>
public readonly record struct LocationId(Guid Value)
{
    public static LocationId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
