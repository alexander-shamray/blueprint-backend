using Common.Application;
using Inventory.Application.Locations;
using Inventory.Application.Reservations;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;

namespace Inventory.Application.Stock.ImportStock;

/// <summary>
/// Hands the records the ledger can hold to one transaction, then announces each level that moved and each product the
/// figures left short of what its location has committed (ADR-332).
/// </summary>
public sealed class ImportStockHandler(IStockLedger ledger, IStockItemRepository items, TimeProvider clock)
    : ICommandHandler<ImportStockCommand, Result<ImportStockResult>>
{
    public async Task<Result<ImportStockResult>> HandleAsync(ImportStockCommand command, CancellationToken ct)
    {
        var location = new LocationId(command.LocationId);
        List<ImportedBatch> batches = [];
        List<RefusedStockRecord> refused = [];

        foreach (StockRecord record in command.Records ?? throw Unvalidated(nameof(command.Records)))
        {
            string batch = record.BatchCode ?? StockBatch.NoBatch;
            decimal onHand = record.OnHand ?? throw Unvalidated(nameof(record.OnHand));

            if (StockRefusals.Of(batch, onHand, record.Expiry, record.SellableUntil) is { } reason)
            {
                refused.Add(new RefusedStockRecord(record.ProductId, batch, reason));
                continue;
            }

            batches.Add(
                new ImportedBatch(
                    new ProductId(record.ProductId),
                    batch,
                    onHand,
                    record.Expiry,
                    record.SellableUntil));
        }

        ImportKind kind = Enum.Parse<ImportKind>(command.Kind ?? throw Unvalidated(nameof(command.Kind)));
        ImportEnd? end = command.Last == true
            ? new ImportEnd(
                [.. (command.SettledOrderIds ?? []).Distinct().Select(id => new OrderId(id))],
                command.AsOf ?? throw Unvalidated(nameof(command.AsOf)))
            : null;

        ImportOutcome outcome = await ledger.ImportAsync(
            new ImportPage(location, kind == ImportKind.Snapshot ? command.ReadId : null, batches, end),
            ct);
        if (outcome.Source is null)
            return Result.Failure<ImportStockResult>(LocationErrors.NotFound);
        if (outcome.Source == StockSource.Local)
            return Result.Failure<ImportStockResult>(StockErrors.CountedHere);

        // Loaded after the statements, as SetOnHandHandler loads, so the row tracked is the one they left.
        IReadOnlyDictionary<ProductId, StockItem> loaded = await items.ListAsync(
            [.. outcome.Levels.Select(l => l.ProductId).Union(outcome.Shortfalls)],
            ct);
        foreach (ReservedLevel level in outcome.Levels)
            Item(loaded, level.ProductId).Announce(level);
        foreach (ProductId product in outcome.Shortfalls)
            Item(loaded, product).AnnounceShortfall(location, clock.GetUtcNow());

        return Result.Success(new ImportStockResult(refused));
    }

    private static StockItem Item(IReadOnlyDictionary<ProductId, StockItem> loaded, ProductId product) =>
        loaded.GetValueOrDefault(product) ??
            throw new InvalidOperationException($"StockItems has no row for {product} after the import.");

    private static InvalidOperationException Unvalidated(string member) =>
        new($"ImportStockCommand reached the handler with no {member}; the validator refuses that (§6.4).");
}
