namespace Catalog.Application.Products.GetOwnProduct;

/// <summary>Every member a seller sets on a product, so a whole-set write starts from what is there (§6.5).</summary>
public sealed record OwnProductDetailDto(
    Guid ProductId,
    string Name,
    string? ThumbnailUrl,
    decimal Amount,
    string Currency,
    string Unit,
    decimal QuantityStep,
    decimal QuantityTolerance,
    DateTimeOffset PublishedAt,
    DateTimeOffset? WithdrawnAt,
    string? ExternalId,
    string? AccountingName,
    int MinimumRemainingShelfLifeDays)
{
    /// <summary>An init member and not a parameter, since Dapper builds the row through the constructor.</summary>
    public IReadOnlyList<string> Barcodes { get; init; } = [];
}
