using Common.Application;
using Inventory.Domain.Locations;

namespace Inventory.Application.Locations.RerankLocation;

public sealed class RerankLocationHandler(ILocationRepository locations)
    : ICommandHandler<RerankLocationCommand, Result>
{
    public async Task<Result> HandleAsync(RerankLocationCommand command, CancellationToken ct)
    {
        Location? location = await locations.GetAsync(new LocationId(command.LocationId), ct);
        if (location is null)
            return Result.Failure(LocationErrors.NotFound);

        int rank = command.Rank ??
            throw new InvalidOperationException(
                "RerankLocationCommand reached the handler with no rank; the validator refuses that (§6.4).");
        location.Rerank(rank);

        return Result.Success();
    }
}
