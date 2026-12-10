using Common.Application;
using Inventory.Domain.Locations;

namespace Inventory.Application.Locations.CreateLocation;

/// <summary>Checks the bound and the code, and adds the location (ADR-316).</summary>
public sealed class CreateLocationHandler(ILocationRepository locations)
    : ICommandHandler<CreateLocationCommand, Result<Guid>>
{
    public async Task<Result<Guid>> HandleAsync(CreateLocationCommand command, CancellationToken ct)
    {
        // Each read holds its range to the commit, so a second writer waits and is refused by the rule (ADR-283).
        if (await locations.CountAsync(ct) >= Location.MaxLocations)
            return Result.Failure<Guid>(LocationErrors.Full);
        if (await locations.IsCodeTakenAsync(command.Code, ct))
            return Result.Failure<Guid>(LocationErrors.CodeTaken);

        int rank = command.Rank ??
            throw new InvalidOperationException(
                "CreateLocationCommand reached the handler with no rank; the validator refuses that (§6.4).");
        var location = Location.Create(command.Code, command.Name, rank);
        locations.Add(location);

        // No SaveChangesAsync: TransactionBehavior owns the commit (§6.3).
        return Result.Success(location.Id.Value);
    }
}
