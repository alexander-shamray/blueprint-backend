using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>
/// Raised by <see cref="Product.SetText"/> on any change of a published product's text, for the one-product read's
/// cache alone: no contract carries it, so it never leaves Catalog (ADR-304).
/// </summary>
public sealed record ProductTextChangedDomainEvent(ProductId ProductId, DateTimeOffset OccurredAt) : IDomainEvent;
