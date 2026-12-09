namespace Catalog.Application.Products.GetProduct;

/// <summary>
/// The listing's row and the text and attributes a product's page shows besides (ADR-284, ADR-295), in the row's
/// order, so Dapper's positional mapping holds.
/// </summary>
public sealed record ProductPageDto(
    Guid ProductId,
    string Name,
    string? ThumbnailUrl,
    decimal Amount,
    string Currency,
    DateTimeOffset PublishedAt,
    int? QuantityAvailable,
    string? Description,
    string Unit,
    string? Brand,
    string? Composition,
    decimal? NetContentAmount,
    string? NetContentUnit,
    int? ShelfLifeDays)
{
    /// <summary>An init member and not a parameter, since Dapper builds the row through the constructor.</summary>
    public IReadOnlyList<ProductLocalisationDto> Localisations { get; init; } = [];

    /// <summary>Computed on every read from the price and the net content, never cached or stored (ADR-295).</summary>
    public PricePerMeasureDto? PricePerKilogramOrLitre { get; init; }
}

/// <summary>A product's name and description in one locale, which a caller picks from by its own (ADR-284).</summary>
public sealed record ProductLocalisationDto(string Locale, string Name, string? Description);

/// <summary>The price of one kilogram or litre, <see cref="Per"/> saying which, in the price's currency.</summary>
public sealed record PricePerMeasureDto(decimal Amount, string Currency, string Per);
