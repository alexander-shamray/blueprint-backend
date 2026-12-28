using System.Collections.Concurrent;
using Common.Application;
using Exchange.Application.Connector;
using Exchange.Application.Journal;
using Exchange.Application.Neighbours;
using Exchange.Application.Sales;
using Exchange.Domain.Flows;
using Exchange.Domain.Sales;
using Exchange.Infrastructure.Export;

namespace Exchange.Infrastructure.Import;

/// <summary>Reads one page of a location's figures and hands it to Inventory, by the products' own ids.</summary>
internal sealed class StockPages(
    IErpConnector connector,
    ICatalogImports catalog,
    IStockImports stock,
    ImportState state,
    ExportState sales)
{
    /// <summary>How many unknown identifiers are looked up at once.</summary>
    private const int Lookups = 8;

    public async Task<HandedPage?> StockAsync(ExternalLocation location, FlowRead read, CancellationToken ct)
    {
        ErpStockPage? page = await connector.ReadStockAsync(location.Code, read.After, read.Full, ct);

        // A page of another read than the one gone on with: ending it would set to nothing what the first pages wrote.
        if (page is null || (read.ReadId is { } readId && readId != page.ReadId))
            return null;

        List<JournalEntry> refused = [];
        List<(JournalKey Key, ErpStock Figure)> figures = [];
        foreach (ErpRecord<ErpStock> item in page.Items)
        {
            if (item.Record is { } figure)
                figures.Add((JournalKey.Of(figure.ExternalId, figure.Batch), figure));
            else
            {
                JournalKey key = JournalKey.Of(item.ExternalId, item.Batch);
                refused.Add(new JournalEntry(key, ExchangeRefusals.RecordMalformed, null));
            }
        }

        Dictionary<string, KnownProduct> known = await KnownAsync([.. figures.Select(f => f.Figure.ExternalId)], ct);
        Dictionary<(Guid Product, string Batch), JournalKey> sent = [];
        List<StockImport> records = [];
        foreach ((JournalKey key, ErpStock figure) in figures)
        {
            if (!known.TryGetValue(figure.ExternalId, out KnownProduct? product))
            {
                refused.Add(new JournalEntry(key, ExchangeRefusals.ProductUnknown, null));
                continue;
            }

            sent[(product.ProductId, figure.Batch)] = key;
            records.Add(
                new StockImport(
                    product.ProductId,
                    figure.Batch,
                    figure.Quantity,
                    figure.Expiry,
                    SellableUntil(figure.Expiry, product.ShelfLifeMarginDays)));
        }

        // Settled with the page that ends the read: an earlier one would show a sold unit as available (ADR-332). A
        // close is on this platform's clock, so an ERP's that runs fast counts none made since the read began.
        DateTimeOffset closedBefore = page.AsOf < read.Began ? page.AsOf : read.Began;
        IReadOnlyList<ExportState.CountedSale> counted = page.More
            ? []
            : await sales.CountedAsync(location.LocationId, page.DocumentsThrough, closedBefore, ct);

        // Sent with no records too: the last page confirms the figures Inventory holds (ADR-332).
        IReadOnlyList<RefusedStock> answered = await stock.ImportAsync(
            new StockImportPage(
                location.LocationId,
                read.Full,
                page.ReadId,
                records,
                page.More ? null : page.AsOf,
                [.. counted.Select(sale => sale.OrderId)]),
            ct);
        foreach (RefusedStock refusal in answered)
        {
            if (sent.Remove((refusal.ProductId, refusal.BatchCode), out JournalKey? key))
                refused.Add(new JournalEntry(key, refusal.Reason, null));
        }

        return new HandedPage(
            page.Next,
            page.More,
            page.ReadId,
            refused,
            [.. sent.Values],
            [.. known.Values],
            Unchanged: 0,
            page.More
                ? null
                : new SalesCounted(
                    location.Code,
                    page.DocumentsThrough,
                    [.. counted.Select(sale => new DocumentId(sale.DocumentId))]));
    }

    /// <summary>The products the page names, each one the map lacks asked of Catalog once.</summary>
    private async Task<Dictionary<string, KnownProduct>> KnownAsync(string[] externalIds, CancellationToken ct)
    {
        HashSet<string> named = new(externalIds, StringComparer.Ordinal);

        // One Catalog could not have is not asked for: its read answers 400, and the map takes "A " for "A".
        named.RemoveWhere(id =>
            !ThirdPartyText.Recordable(id, JournalKey.MaxLength) || id.Trim().Length != id.Length);

        Dictionary<string, KnownProduct> known = await state.KnownAsync(named, ct);
        named.ExceptWith(known.Keys);

        ConcurrentBag<KnownProduct> found = [];
        await Parallel.ForEachAsync(
            named,
            new ParallelOptions { MaxDegreeOfParallelism = Lookups, CancellationToken = ct },
            async (id, token) =>
            {
                if (await catalog.FindProductAsync(id, token) is { } product)
                    found.Add(product);
            });

        foreach (KnownProduct product in found)
            known[product.ExternalId] = product;

        return known;
    }

    // No earlier than time begins, or an expiry in the first days of it would fail the page.
    private static DateTimeOffset? SellableUntil(DateTimeOffset? expiry, int marginDays)
    {
        if (expiry is not { } at)
            return null;

        TimeSpan margin = TimeSpan.FromDays(marginDays);

        return at - DateTimeOffset.MinValue > margin ? at - margin : DateTimeOffset.MinValue;
    }
}
