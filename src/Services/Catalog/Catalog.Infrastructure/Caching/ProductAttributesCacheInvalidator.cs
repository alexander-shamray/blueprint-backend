using Catalog.Application.Products.GetProduct;
using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Infrastructure.Caching;

/// <summary>§8.4's own-cache half of an attribute change, the one stage the event has (ADR-295).</summary>
/// <remarks>Public, since §6.2's scan skips internal types.</remarks>
public sealed class ProductAttributesCacheInvalidator(IProductReadCache cache)
    : IProjectionHandler<ProductAttributesChangedDomainEvent>
{
    public async Task HandleAsync(ProductAttributesChangedDomainEvent domainEvent, CancellationToken ct) =>
        await cache.InvalidateAsync(domainEvent.ProductId.Value, ct);
}
