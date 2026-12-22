using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>
/// Raised by <see cref="Product.SetSuspended"/> when a published product goes off sale, and by
/// <see cref="Product.PublishDraft"/> for a draft its source suspended (ADR-362).
/// </summary>
public sealed record ProductSuspendedDomainEvent(
    ProductId ProductId,
    DateTimeOffset OccurredAt) : IDomainEvent;
