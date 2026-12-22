using Common.Application;
using Inventory.Application.Reservations;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;

namespace Inventory.Application.Locations.SetLocationEnabled;

/// <summary>
/// Sets the flag through the ledger, which holds the location first, then announces the level of every product it
/// holds; a repeat moves nothing and announces nothing (ADR-321).
/// </summary>
public sealed class SetLocationEnabledHandler(
    IStockLedger ledger,
    ILocationRepository locations,
    IStockItemRepository items,
    TimeProvider clock)
    : ICommandHandler<SetLocationEnabledCommand, Result>
{
    public async Task<Result> HandleAsync(SetLocationEnabledCommand command, CancellationToken ct)
    {
        var id = new LocationId(command.LocationId);
        bool enabled = command.Enabled ??
            throw new InvalidOperationException(
                "SetLocationEnabledCommand reached the handler with no flag; the validator refuses that (§6.4).");

        bool? was = await ledger.SetEnabledAsync(id, enabled, ct);
        if (was is null)
            return Result.Failure(LocationErrors.NotFound);

        // The age is checked on a change alone, so a repeat stays convergent whatever the clock has done (ADR-321).
        if (was == enabled)
            return Result.Success();

        // Loaded after the write, which holds the row, so the source and its confirmation cannot move under the rule.
        Location location = await locations.GetAsync(id, ct) ??
            throw new InvalidOperationException($"Location {id} vanished under the ledger's write.");
        if (enabled && !location.MayEnable(clock.GetUtcNow()))
            return Result.Failure(LocationErrors.Unconfirmed);

        IReadOnlyList<ReservedLevel> levels = await ledger.RelevelAsync(id, ct);
        IReadOnlyDictionary<ProductId, StockItem> loaded = await items.ListAsync(
            [.. levels.Select(l => l.ProductId)],
            ct);
        foreach (ReservedLevel level in levels)
        {
            StockItem item = loaded.GetValueOrDefault(level.ProductId) ??
                throw new InvalidOperationException($"StockItems has no row for {level.ProductId} after the ledger.");
            item.Announce(level);
        }

        return Result.Success();
    }
}
