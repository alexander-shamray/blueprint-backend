using Catalog.Application.Products.GetProduct;
using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Infrastructure.Caching;

/// <summary>§8.4's own-cache half of a product's new category, the one stage the event has (ADR-297).</summary>
/// <remarks>Public, since §6.2's scan skips internal types.</remarks>
public sealed class ProductCategoryCacheInvalidator(IProductReadCache cache)
    : IProjectionHandler<ProductCategorisedDomainEvent>
{
    public async Task HandleAsync(ProductCategorisedDomainEvent domainEvent, CancellationToken ct) =>
        await cache.InvalidateAsync(domainEvent.ProductId.Value, ct);
}
