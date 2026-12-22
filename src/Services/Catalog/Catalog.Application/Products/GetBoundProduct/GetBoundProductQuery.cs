using Common.Application;

namespace Catalog.Application.Products.GetBoundProduct;

/// <summary>What an import's sender keeps of one product, for an identifier it has not met (ADR-362).</summary>
public sealed record GetBoundProductQuery(Guid SellerId, string ExternalId) : IQuery<Result<BoundProductDto>>;
