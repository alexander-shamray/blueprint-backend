using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Persistence;

/// <summary>§5.6's implementation half, matching the port.</summary>
internal sealed class LocationRepository(InventoryDbContext db) : ILocationRepository
{
    public Task<Location?> GetAsync(LocationId id, CancellationToken ct) =>
        db.Locations.SingleOrDefaultAsync(l => l.Id == id, ct);

    // XLOCK, since the ledger's hold is a shared lock, which an update lock would let through.
    public Task LockAsync(LocationId id, CancellationToken ct) =>
        db.Database
            .SqlQuery<Guid>(
                $"SELECT Value = l.Id FROM inventory.Locations l WITH (XLOCK, HOLDLOCK) WHERE l.Id = {id.Value}")
            .ToListAsync(ct);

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

    // Read as committed: a disable waits on every product the location holds, so no reservation's take there is still
    // in flight once it has committed, and LockAsync keeps an amendment's out (ADR-321).
    public async Task<bool> HasOpenLinesAsync(LocationId id, CancellationToken ct) =>
        await db.Database
            .SqlQuery<bool>(
                $"""
                SELECT Value = CAST(CASE
                    WHEN EXISTS (
                        SELECT 1
                        FROM inventory.LocationStocks s
                        WHERE s.LocationId = {id.Value}
                            AND s.Committed <> 0
                    ) THEN 1
                    WHEN EXISTS (
                        SELECT 1
                        FROM inventory.ReservationLines rl
                            INNER JOIN inventory.Reservations r
                                ON r.OrderId = rl.OrderId
                        WHERE rl.LocationId = {id.Value}
                            AND rl.Settled = 0
                            AND r.Status = {nameof(ReservationStatus.Reserved)}
                    ) THEN 1
                    ELSE 0
                END AS bit)
                """)
            .SingleAsync(ct);
}
