namespace Catalog.Application.Products.GetProduct;

/// <summary>
/// The listing's row and the text a product's page shows besides (ADR-284), in the row's order, so Dapper's
/// positional mapping holds.
/// </summary>
public sealed record ProductDetailDto(
    Guid ProductId,
    string Name,
    string? ThumbnailUrl,
    decimal Amount,
    string Currency,
    DateTimeOffset PublishedAt,
    int? QuantityAvailable,
    string? Description)
{
    /// <summary>An init member and not a parameter, since Dapper builds the row through the constructor.</summary>
    public IReadOnlyList<ProductLocalisationDto> Localisations { get; init; } = [];
}

/// <summary>A product's name and description in one locale, which a caller picks from by its own (ADR-284).</summary>
public sealed record ProductLocalisationDto(string Locale, string Name, string? Description);
