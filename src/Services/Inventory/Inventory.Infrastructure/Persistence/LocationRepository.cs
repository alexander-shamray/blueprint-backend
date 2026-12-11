using Inventory.Domain.Locations;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Persistence;

/// <summary>§5.6's implementation half, matching the port.</summary>
internal sealed class LocationRepository(InventoryDbContext db) : ILocationRepository
{
    public Task<Location?> GetAsync(LocationId id, CancellationToken ct) =>
        db.Locations.SingleOrDefaultAsync(l => l.Id == id, ct);

    public void Add(Location location) => db.Locations.Add(location);

    public async Task<LocationId?> GetSoleAsync(CancellationToken ct)
    {
        List<Guid> first = await db.Database
            .SqlQuery<Guid>(
                $"""
                SELECT TOP (2) Value = l.Id
                FROM inventory.Locations l
                """)
            .ToListAsync(ct);

        return first.Count == 1 ? new LocationId(first[0]) : null;
    }

    // UPDLOCK and HOLDLOCK keep the table's range until the commit, so a second writer waits here and counts the
    // first's row, and the code read after it sees that row too (Catalog's CategoryRepository's form, ADR-283).
    public async Task<int> CountAsync(CancellationToken ct) =>
        await db.Database
            .SqlQuery<int>(
                $"""
                SELECT Value = COUNT(*)
                FROM inventory.Locations l WITH (UPDLOCK, HOLDLOCK)
                """)
            .SingleAsync(ct);

    public async Task<bool> IsCodeTakenAsync(string code, CancellationToken ct)
    {
        List<Guid> holders = await db.Database
            .SqlQuery<Guid>(
                $"""
                SELECT Value = l.Id
                FROM inventory.Locations l WITH (UPDLOCK, HOLDLOCK)
                WHERE l.Code = {code}
                """)
            .ToListAsync(ct);

        return holders.Count > 0;
    }
}
