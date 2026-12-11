namespace Inventory.Domain.Locations;

/// <summary>Collection-like access to the aggregate root, one per aggregate (§5.6).</summary>
/// <remarks>Writes load through here; the list is read through Dapper, never here (§6.5).</remarks>
public interface ILocationRepository
{
    Task<Location?> GetAsync(LocationId id, CancellationToken ct);

    /// <summary>The one location there is, or null when there are more, which a count must then name.</summary>
    Task<LocationId?> GetSoleAsync(CancellationToken ct);

    void Add(Location location);

    /// <summary>How many locations there are, held against a second writer until the transaction ends.</summary>
    Task<int> CountAsync(CancellationToken ct);

    /// <summary>Whether a location has the code, in the column's collation, held as the count is.</summary>
    Task<bool> IsCodeTakenAsync(string code, CancellationToken ct);

    /// <summary>
    /// Whether the location holds a reservation line that is neither released nor fulfilled, or anything committed.
    /// </summary>
    Task<bool> HasOpenLinesAsync(LocationId id, CancellationToken ct);
}
