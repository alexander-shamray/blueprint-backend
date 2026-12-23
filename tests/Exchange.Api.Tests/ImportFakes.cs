using Exchange.Application.Connector;
using Exchange.Application.Neighbours;
using Exchange.Domain.Sales;

namespace Exchange.Api.Tests;

/// <summary>An ERP whose every page a test writes; it has nothing until told otherwise.</summary>
internal sealed class FakeErp : IErpConnector
{
    public static readonly Guid ReadId = Guid.Parse("0199e0a0-0000-7000-8000-00000000000a");

    public static readonly DateTimeOffset AsOf = new(2026, 12, 23, 11, 59, 0, TimeSpan.Zero);

    /// <summary>Each page asked for, as flow, form and cursor.</summary>
    public List<string> Asked { get; } = [];

    public ErpCapabilities Offered { get; set; } = new(Products: true, Prices: true, Stock: true, Documents: true);

    public Func<string?, ErpPage<ErpProduct>?> Products { get; set; } = _ => Page<ErpProduct>("products-1");

    public Func<string?, ErpPage<ErpPrice>?> Prices { get; set; } = _ => Page<ErpPrice>("prices-1");

    public Func<string?, bool, ErpStockPage?> Stock { get; set; } = (_, _) => StockPage("stock-1");

    public sealed record Sale(string Code, long Number, OrderId Order, DocumentContent Content);

    /// <summary>Each document sent, whatever it was answered with.</summary>
    public List<Sale> Posted { get; } = [];

    public List<(string Code, long Number, SaleStatus Status, DateTimeOffset At)> Statuses { get; } = [];

    /// <summary>What a document is answered with; a fault is thrown.</summary>
    public Func<Sale, SaleRefusal?> Answer { get; set; } = _ => null;

    public Func<long, SaleRefusal?> AnswerStatus { get; set; } = _ => null;

    /// <summary>What happens while a document is with the ERP, another host's act among them.</summary>
    public Func<Task> Answering { get; set; } = () => Task.CompletedTask;

    /// <summary>What happens as the ERP says what it offers, which a sale's turn asks once it is taken.</summary>
    public Func<Task> Offering { get; set; } = () => Task.CompletedTask;

    public async Task<ErpCapabilities> GetCapabilitiesAsync(CancellationToken ct)
    {
        await Offering();

        return Offered;
    }

    public Task<ErpPage<ErpProduct>?> ReadProductsAsync(string? after, CancellationToken ct)
    {
        Asked.Add($"products after {after ?? "none"}");
        return Task.FromResult(Products(after));
    }

    public Task<ErpPage<ErpPrice>?> ReadPricesAsync(string? after, CancellationToken ct)
    {
        Asked.Add($"prices after {after ?? "none"}");
        return Task.FromResult(Prices(after));
    }

    public Task<ErpStockPage?> ReadStockAsync(string code, string? after, bool snapshot, CancellationToken ct)
    {
        Asked.Add($"{code} {(snapshot ? "snapshot" : "changes")} after {after ?? "none"}");
        return Task.FromResult(Stock(after, snapshot));
    }

    public async Task<SaleRefusal?> PutDocumentAsync(
        string code,
        long number,
        OrderId order,
        DocumentContent content,
        CancellationToken ct)
    {
        Sale sale = new(code, number, order, content);

        // Locations send at once.
        lock (Posted)
            Posted.Add(sale);
        await Answering();

        return Answer(sale);
    }

    public Task<SaleRefusal?> PutStatusAsync(
        string code,
        long number,
        SaleStatus status,
        DateTimeOffset occurredAt,
        CancellationToken ct)
    {
        lock (Statuses)
            Statuses.Add((code, number, status, occurredAt));

        return Task.FromResult(AnswerStatus(number));
    }

    public static ErpPage<T> Page<T>(string next, params ErpRecord<T>[] items)
        where T : class =>
        new(items, next, More: false);

    public static ErpStockPage StockPage(string next, params ErpRecord<ErpStock>[] items) =>
        new(items, next, More: false, ReadId, DocumentsThrough: 0, AsOf);

    public static ErpRecord<ErpProduct> Product(string externalId) =>
        new(externalId, new ErpProduct(externalId, externalId, "C62", [], ForSale: true, Deleted: false));

    public static ErpRecord<ErpPrice> Price(string externalId, long minor, string currency = "EUR") =>
        new(externalId, new ErpPrice(externalId, minor, currency));

    public static ErpRecord<ErpStock> Figure(
        string externalId,
        decimal quantity,
        string batch = "",
        DateTimeOffset? expiry = null) =>
        new(externalId, new ErpStock(externalId, batch, quantity, expiry));
}

/// <summary>A Catalog that takes every record but those a test names.</summary>
internal sealed class FakeCatalog : ICatalogImports
{
    public const int MarginDays = 2;

    /// <summary>Products by external identifier, whoever wrote them.</summary>
    public Dictionary<string, Guid> Known { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, RefusalReason> Refused { get; } = new(StringComparer.Ordinal);

    public List<ProductImport> Products { get; } = [];

    public List<PriceImport> Prices { get; } = [];

    /// <summary>What happens as a page of products arrives, a fault or another host's act among them.</summary>
    public Func<Task> Arriving { get; set; } = () => Task.CompletedTask;

    public async Task<IReadOnlyList<ImportAnswer>> ImportProductsAsync(
        IReadOnlyList<ProductImport> records,
        CancellationToken ct)
    {
        await Arriving();
        Products.AddRange(records);

        return [.. records.Select(record => Answer(record.ExternalId))];
    }

    public Task<IReadOnlyList<ImportAnswer>> ImportPricesAsync(IReadOnlyList<PriceImport> records, CancellationToken ct)
    {
        Prices.AddRange(records);

        return Task.FromResult<IReadOnlyList<ImportAnswer>>([.. records.Select(record => Answer(record.ExternalId))]);
    }

    public Task<KnownProduct?> FindProductAsync(string externalId, CancellationToken ct)
    {
        lock (Known)
        {
            return Task.FromResult(
                Known.TryGetValue(externalId, out Guid id) ? new KnownProduct(externalId, id, MarginDays) : null);
        }
    }

    private ImportAnswer Answer(string externalId)
    {
        if (Refused.TryGetValue(externalId, out RefusalReason? refusal))
            return new ImportAnswer(false, null, refusal);

        if (!Known.TryGetValue(externalId, out Guid id))
            Known[externalId] = id = Guid.CreateVersion7();

        return new ImportAnswer(true, new KnownProduct(externalId, id, MarginDays), null);
    }
}

/// <summary>An Inventory that takes every figure but those a test names, and confirms a location as the real one does.
/// </summary>
internal sealed class FakeStock : IStockImports
{
    public static readonly Guid Shop = Guid.Parse("0199e0a0-0000-7000-8000-000000000011");

    public List<ExternalLocation> Locations { get; } = [new(Shop, "SHOP-1", Confirmed: false)];

    public Dictionary<Guid, string> Refused { get; } = [];

    public List<StockImportPage> Pages { get; } = [];

    public bool Down { get; set; }

    /// <summary>What happens as a page arrives, a fault among them.</summary>
    public Action Arriving { get; set; } = () => { };

    public Task<IReadOnlyList<ExternalLocation>> GetExternalLocationsAsync(CancellationToken ct) =>
        Down
            ? throw new HttpRequestException("Inventory is down.")
            : Task.FromResult<IReadOnlyList<ExternalLocation>>([.. Locations]);

    public Task<IReadOnlyList<RefusedStock>> ImportAsync(StockImportPage page, CancellationToken ct)
    {
        Arriving();
        Pages.Add(page);
        if (page.AsOf is not null)
        {
            int at = Locations.FindIndex(location => location.LocationId == page.LocationId);
            Locations[at] = Locations[at] with { Confirmed = true };
        }

        return Task.FromResult<IReadOnlyList<RefusedStock>>(
        [
            .. page.Records
                .Where(record => Refused.ContainsKey(record.ProductId))
                .Select(record => new RefusedStock(record.ProductId, record.BatchCode, Refused[record.ProductId]))
        ]);
    }
}
