using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>
/// Raised by <see cref="Product.SetText"/> when a published product's name or a localised one changes, carrying
/// what the <c>ProductRenamed</c> contract takes from the domain (§5.5), both members whole (ADR-304).
/// </summary>
public sealed record ProductRenamedDomainEvent(
    ProductId ProductId,
    string Name,
    IReadOnlyDictionary<string, string> Names,
    DateTimeOffset OccurredAt) : IDomainEvent;
