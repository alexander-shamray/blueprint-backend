using System.Data;
using System.Text.Json;
using Common.Application;
using Dapper;
using Exchange.Application.Neighbours;
using Exchange.Domain.Flows;
using Exchange.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Exchange.Infrastructure.Import;

/// <summary>What a cycle reads of its own tables, outside any unit of work.</summary>
internal sealed class ImportState(IDbConnectionFactory connections, ExchangeDbContext db)
{
    private const string KnownSql =
        $"""
        SELECT p.ExternalId, p.ProductId, p.ShelfLifeMarginDays
        FROM exchange.KnownProducts p
        INNER JOIN OPENJSON(@Ids) WITH (Id nvarchar(64) '$') i
            ON p.ExternalId = i.Id COLLATE {Collations.Ordinal};
        """;

    // A location counted here again keeps neither its cursor nor its refusals: its next figures are another read's.
    private const string ForgetSql =
        """
        DECLARE @Gone TABLE (Id varchar(50) PRIMARY KEY);

        DELETE f
        OUTPUT deleted.Id INTO @Gone
        FROM exchange.ImportFlows f
        WHERE f.LocationId IS NOT NULL
            AND f.LocationId NOT IN (SELECT i.Id FROM OPENJSON(@Locations) WITH (Id uniqueidentifier '$') i);

        DELETE r
        FROM exchange.Refusals r
        INNER JOIN @Gone g
            ON g.Id = r.Flow;
        """;

    /// <summary>The flow as it stands, or a new one, which nothing here saves.</summary>
    public async Task<ImportFlow> FlowAsync(FlowKey id, FlowKind kind, Guid? locationId, CancellationToken ct) =>
        await db.ImportFlows.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id, ct) ??
            new ImportFlow(id, kind, locationId);

    public async Task<Dictionary<string, KnownProduct>> KnownAsync(
        IReadOnlyCollection<string> externalIds,
        CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        IEnumerable<KnownProduct> known = await connection.QueryAsync<KnownProduct>(
            new CommandDefinition(
                KnownSql,
                new { Ids = JsonSerializer.Serialize(externalIds) },
                cancellationToken: ct));

        return known.ToDictionary(p => p.ExternalId, StringComparer.Ordinal);
    }

    /// <summary>The locations whose stock has a flow, whatever Inventory says of them now.</summary>
    public async Task<IReadOnlyList<Guid>> StockLocationsAsync(CancellationToken ct) =>
        await db.ImportFlows
            .AsNoTracking()
            .Where(f => f.LocationId != null)
            .Select(f => f.LocationId!.Value)
            .ToListAsync(ct);

    /// <summary>Drops the flow of each location that is no longer another system's to count.</summary>
    public async Task ForgetOthersAsync(IEnumerable<Guid> locations, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();
        connection.Open();
        using IDbTransaction transaction = connection.BeginTransaction();

        await connection.ExecuteAsync(
            new CommandDefinition(
                ForgetSql,
                new { Locations = JsonSerializer.Serialize(locations) },
                transaction,
                cancellationToken: ct));
        transaction.Commit();
    }
}
