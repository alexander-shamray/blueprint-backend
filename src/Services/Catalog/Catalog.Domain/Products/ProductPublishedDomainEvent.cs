using Catalog.Domain.Common;
using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>
/// Raised by <see cref="Product.Publish"/> and <see cref="Product.PublishDraft"/>, carrying what the <c>ProductPublished</c> contract takes from the
/// domain (§5.5); the mapper flattens it and supplies the rest of the envelope (§9.3).
/// </summary>
public sealed record ProductPublishedDomainEvent(
    ProductId ProductId,
    string Name,
    string? ThumbnailUrl,
    Money Price,
    string Unit,
    decimal QuantityStep,
    decimal QuantityTolerance,
    string? ExternalId,
    IReadOnlyList<string> Barcodes,
    IReadOnlyDictionary<string, string> Names,
    DateTimeOffset OccurredAt) : IDomainEvent;
