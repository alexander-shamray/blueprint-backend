using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>
/// Raised by <see cref="Product.SetGallery"/> on a published product, for the one-product read's cache alone, as
/// the attribute event is: no contract carries it (ADR-284, ADR-300).
/// </summary>
public sealed record ProductGalleryChangedDomainEvent(ProductId ProductId, DateTimeOffset OccurredAt) : IDomainEvent;
