using Catalog.Application.Products.GetProduct;

namespace Catalog.Application.Products.GetOwnProduct;

/// <summary>Every member a seller sets on a product, so a whole-set write starts from what is there (§6.5).</summary>
/// <remarks>A draft's price may be absent until its seller sets one (ADR-293).</remarks>
public sealed record OwnProductDetailDto(
    Guid ProductId,
    string Name,
    string? ThumbnailUrl,
    decimal? Amount,
    string? Currency,
    string Unit,
    decimal QuantityStep,
    decimal QuantityTolerance,
    string? TaxCategory,
    DateTimeOffset PublishedAt,
    DateTimeOffset? WithdrawnAt,
    string Status,
    bool SuspendedBySource,
    bool SuspendedByOperator,
    string? ExternalId,
    string? AccountingName,
    int MinimumRemainingShelfLifeDays,
    string? Description,
    string? Brand,
    string? Composition,
    decimal? NetContentAmount,
    string? NetContentUnit,
    int? ShelfLifeDays,
    Guid? CategoryId)
{
    /// <summary>An init member and not a parameter, since Dapper builds the row through the constructor.</summary>
    public IReadOnlyList<string> Barcodes { get; init; } = [];

    /// <summary>Init, as <see cref="Barcodes"/> is.</summary>
    public IReadOnlyList<ProductLocalisationDto> Localisations { get; init; } = [];

    /// <summary>In order, each with the key a whole-set write names to keep it (ADR-300); init, as above.</summary>
    public IReadOnlyList<GalleryImageDto> Gallery { get; init; } = [];
}

/// <summary>One image of the gallery: the key <c>SetGalleryCommand</c> takes, and the URL the page shows.</summary>
public sealed record GalleryImageDto(string Key, string Url);
