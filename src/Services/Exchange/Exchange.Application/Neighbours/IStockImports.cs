namespace Exchange.Application.Neighbours;

/// <summary>Inventory's locations and the import of an external one's figures (ADR-332).</summary>
public interface IStockImports
{
    /// <summary>The most records one call hands over, which is Inventory's own maximum.</summary>
    public const int PageSize = 1000;

    /// <summary>The most orders one read settles, Inventory's own maximum too; the rest wait for the next.</summary>
    public const int MaxSettled = 1000;

    /// <summary>Each location another system counts, enabled or not.</summary>
    Task<IReadOnlyList<ExternalLocation>> GetExternalLocationsAsync(CancellationToken ct);

    /// <returns>Every record that was refused; the rest were applied.</returns>
    Task<IReadOnlyList<RefusedStock>> ImportAsync(StockImportPage page, CancellationToken ct);
}

/// <param name="Confirmed">Whether Inventory has a moment its figures were confirmed at.</param>
public sealed record ExternalLocation(Guid LocationId, string Code, bool Confirmed);

/// <param name="AsOf">When the figures were read, on a read's last page, and null on every other.</param>
/// <param name="Settled">The orders whose sale the figures count; none but on a read's last page.</param>
public sealed record StockImportPage(
    Guid LocationId,
    bool Snapshot,
    Guid ReadId,
    IReadOnlyList<StockImport> Records,
    DateTimeOffset? AsOf,
    IReadOnlyList<Guid> Settled);

public sealed record StockImport(
    Guid ProductId,
    string BatchCode,
    decimal OnHand,
    DateTimeOffset? Expiry,
    DateTimeOffset? SellableUntil);

public sealed record RefusedStock(Guid ProductId, string BatchCode, string Reason);
