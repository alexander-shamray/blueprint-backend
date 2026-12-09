using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>
/// Raised by <see cref="Product.Identify"/>, carrying what the <c>ProductIdentifiersChanged</c> contract takes from
/// the domain (§5.5), both members whole; the mapper supplies the rest of the envelope (§9.3).
/// </summary>
public sealed record ProductIdentifiersChangedDomainEvent(
    ProductId ProductId,
    string? ExternalId,
    IReadOnlyList<string> Barcodes,
    DateTimeOffset OccurredAt) : IDomainEvent;
