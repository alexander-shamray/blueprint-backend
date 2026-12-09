using Common.Application;

namespace Catalog.Application.Products.GetProduct;

/// <summary>One product by id, as the listing's row and its text, for a product route's deep link (§6.5).</summary>
public sealed record GetProductQuery(Guid ProductId) : IQuery<Result<ProductDetailDto>>;
