using Exchange.Domain.Flows;
using Microsoft.EntityFrameworkCore;

namespace Exchange.Infrastructure.Persistence;

internal sealed class ImportFlowRepository(ExchangeDbContext db) : IImportFlowRepository
{
    public async Task<ImportFlow> GetOrAddForUpdateAsync(
        FlowKey id,
        FlowKind kind,
        Guid? locationId,
        CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "A flow is held only inside the unit of work's transaction (§6.3).");
        }

        // Held against a person's request for a full read, which would otherwise fail this save on its row version. The
        // first row needs no such lock: only the lease's holder adds one.
        ImportFlow? known = await db.ImportFlows
            .FromSql($"SELECT * FROM exchange.ImportFlows WITH (UPDLOCK) WHERE Id = {id.Value}")
            .SingleOrDefaultAsync(ct);
        if (known is not null)
            return known;

        ImportFlow first = new(id, kind, locationId);
        db.Add(first);
        return first;
    }
}
