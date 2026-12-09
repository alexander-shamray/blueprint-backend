using Catalog.Application.Products.GetProduct;
using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Infrastructure.Caching;

/// <summary>§8.4's own-cache half of a gallery change, the one stage the event has (ADR-300).</summary>
/// <remarks>Public, since §6.2's scan skips internal types.</remarks>
public sealed class ProductGalleryCacheInvalidator(IProductReadCache cache)
    : IProjectionHandler<ProductGalleryChangedDomainEvent>
{
    public async Task HandleAsync(ProductGalleryChangedDomainEvent domainEvent, CancellationToken ct) =>
        await cache.InvalidateAsync(domainEvent.ProductId.Value, ct);
}
