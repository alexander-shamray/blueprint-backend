namespace ErpSimulator;

// The protocol's bodies, named as docs/protocols/erp-exchange-v1.yaml names its schemas.

public sealed record Capabilities(
    bool Products,
    bool Prices,
    bool Stock,
    bool Documents,
    int PageLimit,
    IReadOnlyList<string> Currencies);

public sealed record Page<T>(IReadOnlyList<T> Items, string Next, bool More);

public sealed record Product(
    string ExternalId,
    string? AccountingName,
    string? Unit,
    IReadOnlyList<string>? Barcodes,
    bool? ForSale,
    bool Deleted);

public sealed record Price(string ExternalId, long AmountMinor, string Currency);

public sealed record StockPage(
    IReadOnlyList<Stock> Items,
    string Next,
    bool More,
    Guid ReadId,
    long DocumentsThrough,
    DateTimeOffset AsOf);

public sealed record Stock(string ExternalId, string Batch, string Quantity, DateTimeOffset? Expiry);

/// <summary>What the simulator reads of a document; the rest it keeps with the body, unread.</summary>
public sealed record Document(IReadOnlyList<Line> Lines);

public sealed record Line(string ExternalId, string Quantity, IReadOnlyList<TakenBatch> Batches);

public sealed record TakenBatch(string Batch, string Quantity);

public sealed record DocumentStatus(string Status, DateTimeOffset OccurredAt);

public sealed record Refusal(string Reason, string Message);
