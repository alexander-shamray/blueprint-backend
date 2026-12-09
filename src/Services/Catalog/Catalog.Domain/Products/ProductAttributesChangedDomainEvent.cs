using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>
/// Raised by <see cref="Product.SetAttributes"/> on a published product, for the one-product read's cache alone: no
/// contract carries it, so it never leaves Catalog (ADR-284, ADR-295).
/// </summary>
public sealed record ProductAttributesChangedDomainEvent(ProductId ProductId, DateTimeOffset OccurredAt) : IDomainEvent;
