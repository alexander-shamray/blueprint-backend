using Catalog.Application.Products.GetProduct;
using Catalog.Domain.Products;
using Common.Application;

namespace Catalog.Infrastructure.Caching;

/// <summary>§8.4's own-cache half of a text change, the one stage the event has (ADR-304).</summary>
/// <remarks>Public, since §6.2's scan skips internal types.</remarks>
public sealed class ProductTextCacheInvalidator(IProductReadCache cache)
    : IProjectionHandler<ProductTextChangedDomainEvent>
{
    public async Task HandleAsync(ProductTextChangedDomainEvent domainEvent, CancellationToken ct) =>
        await cache.InvalidateAsync(domainEvent.ProductId.Value, ct);
}
