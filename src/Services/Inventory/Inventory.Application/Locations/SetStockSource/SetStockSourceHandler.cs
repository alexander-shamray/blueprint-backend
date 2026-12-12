using Common.Application;
using Inventory.Application.Reservations;
using Inventory.Domain.Locations;

namespace Inventory.Application.Locations.SetStockSource;

/// <summary>
/// Changes the source only on a disabled location with nothing open there, so no commitment crosses from one
/// settlement rule to the other; a repeat changes nothing (ADR-321).
/// </summary>
/// <remarks>The row version refuses a save that an enable or another change overtook (§7.3).</remarks>
public sealed class SetStockSourceHandler(ILocationRepository locations, IStockLedger ledger)
    : ICommandHandler<SetStockSourceCommand, Result>
{
    public async Task<Result> HandleAsync(SetStockSourceCommand command, CancellationToken ct)
    {
        Location? location = await locations.GetAsync(new LocationId(command.LocationId), ct);
        if (location is null)
            return Result.Failure(LocationErrors.NotFound);

        StockSource source = Enum.Parse<StockSource>(
            command.StockSource ??
            throw new InvalidOperationException(
                "SetStockSourceCommand reached the handler with no source; the validator refuses that (§6.4)."));
        if (source == location.StockSource)
            return Result.Success();

        if (location.Enabled)
            return Result.Failure(LocationErrors.Enabled);
        if (await locations.HasOpenLinesAsync(location.Id, ct))
            return Result.Failure(LocationErrors.Committed);

        await ledger.CloseAsync(location.Id, ct);
        location.ChangeStockSource(source);

        return Result.Success();
    }
}
