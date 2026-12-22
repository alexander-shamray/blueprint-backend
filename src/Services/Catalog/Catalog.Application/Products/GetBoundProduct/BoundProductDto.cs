namespace Catalog.Application.Products.GetBoundProduct;

/// <summary>The two members a product import's answer carries of a product.</summary>
public sealed record BoundProductDto(Guid ProductId, int MinimumRemainingShelfLifeDays);
