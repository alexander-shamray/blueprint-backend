using Catalog.Domain.Common;
using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>
/// Raised by each publication, and again by <see cref="Product.SetTaxCategory"/> on a published product, carrying
/// what the <c>ProductPublished</c> contract takes from the domain (§5.5); the mapper supplies the envelope (§9.3).
/// </summary>
public sealed record ProductPublishedDomainEvent(
    ProductId ProductId,
    string Name,
    string? ThumbnailUrl,
    Money Price,
    string Unit,
    decimal QuantityStep,
    decimal QuantityTolerance,
    string? TaxCategory,
    string? ExternalId,
    IReadOnlyList<string> Barcodes,
    IReadOnlyDictionary<string, string> Names,
    DateTimeOffset OccurredAt) : IDomainEvent;
