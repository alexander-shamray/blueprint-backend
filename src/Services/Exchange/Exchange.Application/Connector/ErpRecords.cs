namespace Exchange.Application.Connector;

/// <summary>One record of a page, or only its identifier where the rest is not what the protocol gives.</summary>
/// <param name="ExternalId">Null where even that cannot be read.</param>
/// <param name="Batch">A figure's batch, by which its refusal is kept, where that much can be read.</param>
public sealed record ErpRecord<T>(string? ExternalId, T? Record, string? Batch = null)
    where T : class;

/// <summary>The members a deleted product may leave null are not read of it.</summary>
public sealed record ErpProduct(
    string ExternalId,
    string? AccountingName,
    string? Unit,
    IReadOnlyList<string>? Barcodes,
    bool? ForSale,
    bool Deleted);

public sealed record ErpPrice(string ExternalId, long AmountMinor, string Currency);

/// <param name="Batch">Empty for goods that have none.</param>
public sealed record ErpStock(string ExternalId, string Batch, decimal Quantity, DateTimeOffset? Expiry);

/// <param name="Next">Where the page after this one, or the next read, goes on from.</param>
public sealed record ErpPage<T>(IReadOnlyList<ErpRecord<T>> Items, string Next, bool More)
    where T : class;

/// <param name="ReadId">The same on every page of one read, as the two below are.</param>
/// <param name="DocumentsThrough">The number of the last accepted document of the location the figures count.</param>
public sealed record ErpStockPage(
    IReadOnlyList<ErpRecord<ErpStock>> Items,
    string Next,
    bool More,
    Guid ReadId,
    long DocumentsThrough,
    DateTimeOffset AsOf);

/// <summary>The flows a connector offers; one it does not is never asked for.</summary>
public sealed record ErpCapabilities(bool Products, bool Prices, bool Stock, bool Documents);
