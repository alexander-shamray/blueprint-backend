// Removed with: Ordering, Privacy
using Microsoft.EntityFrameworkCore;
using Web.Bff.Persistence;

namespace Web.Bff.Privacy;

/// <summary>The subject's orders, with the ids kept of those that go (ADR-098).</summary>
internal sealed class OrderErasure : IErasureStep
{
    public async Task<int> EraseAsync(
        BffDbContext db,
        Guid subjectId,
        string requestId,
        DateTimeOffset erasedAt,
        CancellationToken ct)
    {
        // The ids are kept first, so a shipment or payment event that names no customer cannot give the deleted order a
        // new row (ADR-098). HOLDLOCK takes a key-range lock even where the subject has no order, and keeps it to the
        // commit that writes the audit row: a projection write meanwhile waits, and its erased check then sees that
        // row. An order listing this request was placed after it, so it stays, as the owner's own store keeps it
        // (ADR-099).
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO bff.ErasedOrders (OrderId, ErasedAt)
            SELECT o.OrderId, {erasedAt}
            FROM bff.Orders AS o WITH (UPDLOCK, HOLDLOCK)
            WHERE o.CustomerId = {subjectId}
                AND NOT EXISTS (SELECT 1 FROM OPENJSON(o.ErasedUnder) AS u WHERE u.value = {requestId})
                AND NOT EXISTS (SELECT 1 FROM bff.ErasedOrders AS e WHERE e.OrderId = o.OrderId)
            """,
            ct);

        // The lines go with their order, by the foreign key's cascade (ADR-051).
        return await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            DELETE o FROM bff.Orders AS o
            WHERE o.CustomerId = {subjectId}
                AND NOT EXISTS (SELECT 1 FROM OPENJSON(o.ErasedUnder) AS u WHERE u.value = {requestId})
            """,
            ct);
    }
}
