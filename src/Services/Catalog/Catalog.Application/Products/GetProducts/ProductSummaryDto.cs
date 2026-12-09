using Catalog.Application.Products.GetProduct;

namespace Catalog.Application.Products.GetProducts;

/// <summary>
/// Exactly the shape the listing needs, which the one-product read's record opens with (§6.5), with the price as
/// its two column values, Inventory's level (§3.2) null where never reported, and the unit and net content the price
/// per kilogram or litre is computed from (ADR-298), in the select's order so Dapper's positional mapping holds.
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
    decimal? NetContentAmount,
    string? NetContentUnit)
{
    /// <summary>Computed on every read, as the page's is, and never stored (ADR-295).</summary>
    public PricePerMeasureDto? PricePerKilogramOrLitre { get; init; }
}
