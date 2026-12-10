using Common.Application;
using Inventory.Domain.Locations;

namespace Inventory.Application.Locations.RenameLocation;

public sealed class RenameLocationHandler(ILocationRepository locations)
    : ICommandHandler<RenameLocationCommand, Result>
{
    public async Task<Result> HandleAsync(RenameLocationCommand command, CancellationToken ct)
    {
        Location? location = await locations.GetAsync(new LocationId(command.LocationId), ct);
        if (location is null)
            return Result.Failure(LocationErrors.NotFound);

        location.Rename(command.Name);

        return Result.Success();
    }
}
