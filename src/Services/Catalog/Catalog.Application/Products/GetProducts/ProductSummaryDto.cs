using Catalog.Application.Products.GetProduct;

namespace Catalog.Application.Products.GetProducts;

/// <summary>
/// Exactly the listing's shape, which the one-product read's record opens with (§6.5): the price as its two columns,
/// Inventory's level (§3.2) null where never reported, the unit and step a quantity is ordered in (ADR-311), and the
/// net content the price per kilogram or litre is computed from (ADR-298), in the select's order for Dapper's mapping.
/// </summary>
public sealed record ProductSummaryDto(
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
    string? NetContentUnit)
{
    /// <summary>Computed on every read, as the page's is, and never stored (ADR-295).</summary>
    public PricePerMeasureDto? PricePerKilogramOrLitre { get; init; }
}
