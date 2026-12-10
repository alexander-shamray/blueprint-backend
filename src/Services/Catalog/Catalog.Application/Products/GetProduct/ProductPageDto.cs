using Catalog.Domain.Common;
using Catalog.Domain.Products;

namespace Catalog.Application.Products.GetProduct;

/// <summary>
/// The listing's row and the text, attributes, category and gallery a product's page shows besides (ADR-284,
/// ADR-295, ADR-298, ADR-300), in the row's order, so Dapper's positional mapping holds.
/// </summary>
public sealed record ProductPageDto(
    Guid ProductId,
    string Name,
    string? ThumbnailUrl,
    decimal Amount,
    string Currency,
    DateTimeOffset PublishedAt,
    decimal? QuantityAvailable,
    string Unit,
    decimal QuantityStep,
    decimal? NetContentAmount,
    string? NetContentUnit,
    string? Description,
    string? Brand,
    string? Composition,
    int? ShelfLifeDays,
    Guid? CategoryId)
{
    /// <summary>An init member and not a parameter, since Dapper builds the row through the constructor.</summary>
    public IReadOnlyList<ProductLocalisationDto> Localisations { get; init; } = [];

    /// <summary>The gallery's URLs in its seller's order (ADR-300); init, as the localisations are.</summary>
    public IReadOnlyList<string> Gallery { get; init; } = [];

    /// <summary>Computed on every read from the price and the net content, never cached or stored (ADR-295).</summary>
    public PricePerMeasureDto? PricePerKilogramOrLitre { get; init; }
}

/// <summary>A product's name and description in one locale, which a caller picks from by its own (ADR-284).</summary>
public sealed record ProductLocalisationDto(string Locale, string Name, string? Description);

/// <summary>The price of one kilogram or litre, <see cref="Per"/> saying which, in the price's currency.</summary>
public sealed record PricePerMeasureDto(decimal Amount, string Currency, string Per)
{
    /// <summary>The figure for a row's price, sale unit and net content, or null where it has none (ADR-295).</summary>
    /// <remarks>Both reads call it, so the page and the listing cannot price a row two ways (ADR-298).</remarks>
    public static PricePerMeasureDto? Of(
        decimal amount,
        string currency,
        string unit,
        decimal? netContentAmount,
        string? netContentUnit)
    {
        NetContent? content = netContentAmount is { } net ? NetContent.Of(net, netContentUnit!) : null;

        return NetContent.PricePerKilogramOrLitre(Money.Of(amount, currency), unit, content) is { } perMeasure
            ? new PricePerMeasureDto(perMeasure.Price.Amount, perMeasure.Price.Currency, perMeasure.Per)
            : null;
    }
}
