using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>
/// Raised by <see cref="Product.SetSuspended"/> when the last suspension of a published product is lifted, carrying
/// what the <c>ProductResumed</c> contract takes from the domain (§5.5); the mapper supplies the envelope (§9.3).
/// </summary>
public sealed record ProductResumedDomainEvent(
    ProductId ProductId,
    DateTimeOffset OccurredAt) : IDomainEvent;
