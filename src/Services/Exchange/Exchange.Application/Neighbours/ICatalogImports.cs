namespace Exchange.Application.Neighbours;

/// <summary>Catalog's imports, for the seller this deployment names (ADR-362).</summary>
public interface ICatalogImports
{
    /// <summary>The most records one call hands over.</summary>
    /// <remarks>Below Catalog's own maximum: a page of new products costs it a transaction each, inside one request's
    /// deadline (ADR-362).</remarks>
    public const int PageSize = 200;

    /// <returns>One answer a record, in the call's order.</returns>
    Task<IReadOnlyList<ImportAnswer>> ImportProductsAsync(IReadOnlyList<ProductImport> records, CancellationToken ct);

    /// <returns>One answer a record, in the call's order.</returns>
    Task<IReadOnlyList<ImportAnswer>> ImportPricesAsync(IReadOnlyList<PriceImport> records, CancellationToken ct);

    /// <summary>The product an external identifier names, or null where the seller has none.</summary>
    Task<KnownProduct?> FindProductAsync(string externalId, CancellationToken ct);
}

public sealed record ProductImport(
    string ExternalId,
    string? AccountingName,
    string? Unit,
    IReadOnlyList<string>? Barcodes,
    bool? ForSale,
    bool Deleted);

public sealed record PriceImport(string ExternalId, decimal Amount, string Currency);

/// <param name="Changed">Whether the record moved anything.</param>
/// <param name="Product">The product the record is of; null where it is refused or was deleted before it was known.
/// </param>
/// <param name="Refusal">Why the record was refused, or null.</param>
public sealed record ImportAnswer(bool Changed, KnownProduct? Product, RefusalReason? Refusal);

/// <param name="Code">The owner's own code, or one of <c>ExchangeRefusals</c>.</param>
public sealed record RefusalReason(string Code, string? Message);

/// <param name="ShelfLifeMarginDays">How long before its expiry a batch stops being sold (ADR-283).</param>
public sealed record KnownProduct(string ExternalId, Guid ProductId, int ShelfLifeMarginDays);
