namespace Catalog.Application.Products.GetOwnProducts;

/// <summary>
/// The listing's row plus what a seller's own list keeps and the public reads hide (ADR-074): the withdrawal, the
/// status, a draft's missing price (ADR-293) and the two suspensions (ADR-291). Inventory's level stays last so
/// Dapper's positional mapping holds.
/// </summary>
public sealed record OwnProductDto(
    Guid ProductId,
    string Name,
    string? ThumbnailUrl,
    decimal? Amount,
    string? Currency,
    DateTimeOffset PublishedAt,
    DateTimeOffset? WithdrawnAt,
    string Status,
    bool SuspendedBySource,
    bool SuspendedByOperator,
    decimal? QuantityAvailable);
