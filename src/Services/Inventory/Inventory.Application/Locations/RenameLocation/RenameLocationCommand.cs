using Common.Application;

namespace Inventory.Application.Locations.RenameLocation;

/// <summary>Set the name a person reads; the code another system knows the location by stays (ADR-317).</summary>
public sealed record RenameLocationCommand(Guid LocationId, string Name) : ICommand<Result>;
