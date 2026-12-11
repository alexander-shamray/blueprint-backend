using Common.Application;

namespace Inventory.Application.Locations.SetStockSource;

/// <summary>Hand a location's quantity on hand to the platform or to another system (ADR-321).</summary>
/// <param name="StockSource">A <c>StockSource</c> name, so the wire carries the word rather than its number.</param>
public sealed record SetStockSourceCommand(Guid LocationId, string? StockSource) : ICommand<Result>;
