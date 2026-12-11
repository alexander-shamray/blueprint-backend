using Common.Application;

namespace Inventory.Application.Locations.GetLocations;

/// <summary>Every location, bounded by <c>Location.MaxLocations</c> rather than paged (ADR-317).</summary>
public sealed record GetLocationsQuery : IQuery<IReadOnlyList<LocationDto>>;

/// <param name="StockSource">The <c>StockSource</c> name, as the column holds it.</param>
public sealed record LocationDto(
    Guid LocationId,
    string Code,
    string Name,
    int Rank,
    bool Enabled,
    string StockSource,
    DateTimeOffset? StockAsOf);
