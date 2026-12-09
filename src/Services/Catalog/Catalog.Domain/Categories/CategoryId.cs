namespace Catalog.Domain.Categories;

/// <summary>§5.2's strongly typed identifier, so a category's id cannot be passed where a product's is asked.</summary>
/// <remarks>Version 7 for the creation time it carries, as <c>ProductId</c>'s (§5.2).</remarks>
public readonly record struct CategoryId(Guid Value)
{
    public static CategoryId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
