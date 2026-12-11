using Common.Application;
using Inventory.Application.Reservations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;

namespace Inventory.Application.Stock.SweepExpired;

/// <summary>
/// Announces the level of each product a batch of which, at an enabled location, has stopped being sellable since
/// where the last pass stopped, so Catalog's copy follows the clock as a read does (ADR-325); a pass another replica
/// is running announces nothing.
/// </summary>
public sealed class SweepExpiredStockHandler(IStockLedger ledger, IStockItemRepository items)
    : ICommandHandler<SweepExpiredStockCommand, Result<bool>>
{
    /// <summary>Batches one pass takes, so a backlog is a short transaction a pass rather than one long one.</summary>
    public const int Limit = 500;

    public async Task<Result<bool>> HandleAsync(SweepExpiredStockCommand command, CancellationToken ct)
    {
        SweepOutcome? outcome = await ledger.SweepExpiredAsync(Limit, ct);
        if (outcome is null)
            return Result.Success(false);

        // Loaded after the statements, as SetOnHandHandler loads, so the row tracked is the one they left.
        foreach (ReservedLevel level in outcome.Levels)
        {
            StockItem item = await items.GetAsync(level.ProductId, ct) ??
                throw new InvalidOperationException($"StockItems has no row for {level.ProductId} after the sweep.");
            item.Announce(level);
        }

        return Result.Success(outcome.Filled);
    }
}
