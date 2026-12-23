using Common.Domain;
using Exchange.Application.Connector;
using Exchange.Application.Journal;
using Exchange.Application.Neighbours;
using Exchange.Domain.Flows;

namespace Exchange.Infrastructure.Import;

/// <summary>Reads one page of products or prices and hands it to Catalog.</summary>
internal sealed class CataloguePages(IErpConnector connector, ICatalogImports catalog)
{
    public async Task<HandedPage?> ProductsAsync(FlowRead read, CancellationToken ct) =>
        await connector.ReadProductsAsync(read.After, ct) is { } page
            ? await HandAsync(
                page,
                p => new ProductImport(p.ExternalId, p.AccountingName, p.Unit, p.Barcodes, p.ForSale, p.Deleted),
                catalog.ImportProductsAsync,
                ct)
            : null;

    public async Task<HandedPage?> PricesAsync(FlowRead read, CancellationToken ct) =>
        await connector.ReadPricesAsync(read.After, ct) is { } page
            ? await HandAsync(
                page,
                p => new PriceImport(p.ExternalId, Major(p.AmountMinor, p.Currency), p.Currency),
                catalog.ImportPricesAsync,
                ct)
            : null;

    private static async Task<HandedPage> HandAsync<TRead, TImport>(
        ErpPage<TRead> page,
        Func<TRead, TImport> convert,
        Func<IReadOnlyList<TImport>, CancellationToken, Task<IReadOnlyList<ImportAnswer>>> importAsync,
        CancellationToken ct)
        where TRead : class
    {
        List<JournalEntry> refused = [];
        List<JournalKey> accepted = [];
        List<KnownProduct> products = [];
        List<JournalKey> keys = [];
        List<TImport> records = [];

        foreach (ErpRecord<TRead> item in page.Items)
        {
            JournalKey key = JournalKey.Of(item.ExternalId);
            if (item.Record is { } record)
            {
                keys.Add(key);
                records.Add(convert(record));
            }
            else
            {
                refused.Add(new JournalEntry(key, ExchangeRefusals.RecordMalformed, null));
            }
        }

        // A page of nothing has nothing to ask Catalog.
        IReadOnlyList<ImportAnswer> answers = records.Count == 0 ? [] : await importAsync(records, ct);
        foreach ((JournalKey key, ImportAnswer answer) in keys.Zip(answers))
        {
            if (answer.Refusal is { } refusal)
                refused.Add(new JournalEntry(key, refusal.Code, refusal.Message));
            else
                accepted.Add(key);

            if (answer.Product is { } product)
                products.Add(product);
        }

        int unchanged = answers.Count(answer => answer is { Refusal: null, Changed: false });

        return new HandedPage(page.Next, page.More, null, refused, accepted, products, unchanged);
    }

    // The wire's whole minor units as the amount Catalog keeps (ADR-067).
    private static decimal Major(long minor, string currency)
    {
        decimal amount = minor;
        for (int place = 0; place < CurrencyMinorUnits.Of(currency); place++)
            amount /= 10m;

        return amount;
    }
}
