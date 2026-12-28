using Common.Application;
using Inventory.Application.Locations;
using Inventory.Application.Reservations;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;

namespace Inventory.Application.Stock.SetOnHand;

/// <summary>
/// The hand count, of all the product's stock at a location the request names or the only one there is (ADR-318).
/// </summary>
public sealed class SetOnHandHandler(IStockLedger ledger, IStockItemRepository items, ILocationRepository locations)
    : ICommandHandler<SetOnHandCommand, Result>
{
    public async Task<Result> HandleAsync(SetOnHandCommand command, CancellationToken ct)
    {
        var product = new ProductId(command.ProductId);

        decimal onHand = command.OnHand ??
            throw new InvalidOperationException(
                "SetOnHandCommand reached the handler with no count; the validator refuses that (§6.4).");

        LocationId? location = command.LocationId is { } named
            ? new LocationId(named)
            : await locations.GetSoleAsync(ct);

        if (location is null)
            return Result.Failure(StockErrors.LocationRequired);

        // Held to the commit, so the source read here is the one the count lands under (ADR-321).
        StockSource? source = await ledger.HoldAsync(location.Value, ct);
        if (source is null)
            return Result.Failure(LocationErrors.NotFound);
        if (source == StockSource.External)
            return Result.Failure(StockErrors.CountedElsewhere);

        ReservedLevel? level = await ledger.SetOnHandAsync(location.Value, product, onHand, ct);
        if (level is null)
            return Result.Failure(StockErrors.BelowReserved);

        // Loaded after the statement, so the row it tracks is the one the statement left and nothing is saved twice.
        StockItem item = await items.GetAsync(product, ct) ??
            throw new InvalidOperationException($"StockItems has no row for {product} after the ledger set it.");
        item.Announce(level);

        return Result.Success();
    }
}
