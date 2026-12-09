using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>
/// Raised by <see cref="Product.SetSuspended"/> when a published product goes off sale, carrying what the
/// <c>ProductSuspended</c> contract takes from the domain (§5.5); the mapper supplies the envelope (§9.3).
/// </summary>
public sealed record ProductSuspendedDomainEvent(
    ProductId ProductId,
    DateTimeOffset OccurredAt) : IDomainEvent;
