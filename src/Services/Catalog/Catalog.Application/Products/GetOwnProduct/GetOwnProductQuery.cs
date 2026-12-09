using Common.Application;

namespace Catalog.Application.Products.GetOwnProduct;

/// <summary>One of the caller's own products, with the members only its seller reads (ADR-283).</summary>
public sealed record GetOwnProductQuery(Guid ProductId) : IQuery<Result<OwnProductDetailDto>>;
