using Common.Application;

namespace Inventory.Application.Locations.RerankLocation;

/// <summary>Move a location in the order locations are tried (ADR-316).</summary>
/// <remarks><c>Rank</c> is nullable, so an omitted one is a field-keyed 400 (§10.5) rather than binding as 0.</remarks>
public sealed record RerankLocationCommand(Guid LocationId, int? Rank) : ICommand<Result>;
