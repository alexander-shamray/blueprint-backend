using Common.Application;

namespace Inventory.Application.Locations.CreateLocation;

/// <summary>Add a location, disabled, under the code another system knows it by (ADR-316).</summary>
/// <remarks><c>Rank</c> is nullable, so an omitted one is a field-keyed 400 (§10.5) rather than binding as 0.</remarks>
public sealed record CreateLocationCommand(Guid CommandId, string Code, string Name, int? Rank)
    : ICommand<Result<Guid>>, IIdempotentCommand
{
    /// <summary>Declared, never derived from the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "inventory.location.create";
}
