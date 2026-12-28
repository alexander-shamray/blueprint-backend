using System.Data;
using Common.Application;
using Dapper;
using Exchange.Application.Neighbours;
using Exchange.Domain.Sales;
using Exchange.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Exchange.Infrastructure.Export;

/// <summary>What the export and the import read of the sales, outside any unit of work.</summary>
internal sealed class ExportState(IDbConnectionFactory connections, ExchangeDbContext db)
{
    // An accepted document by its number, and one a person closed by figures read since (ADR-370, ADR-423).
    private static readonly string CountedSql =
        $"""
        SELECT TOP ({IStockImports.MaxSettled}) d.DocumentId, d.OrderId
        FROM exchange.SaleDocuments d
        WHERE d.LocationId = @LocationId
            AND d.SettledAt IS NULL
            AND (
                (d.State = N'Accepted' AND d.Number <= @Through)
                OR (d.State = N'Closed' AND d.ClosedAt < @ClosedBefore))
        ORDER BY d.Number;
        """;

    internal sealed record CountedSale(Guid DocumentId, Guid OrderId);

    /// <summary>The oldest packed orders whose documents are not written.</summary>
    public async Task<IReadOnlyList<OrderId>> WaitingAsync(int most, CancellationToken ct) =>
        await db.SaleOrders
            .AsNoTracking()
            .Where(o => o.AwaitsDocuments)
            .OrderBy(o => o.PackedAt)
            .Select(o => o.Id)
            .Take(most)
            .ToListAsync(ct);

    /// <summary>What a location sends next: its documents by number, then the statuses as they happened.</summary>
    public async Task<SaleDocument?> NextAsync(Guid locationId, CancellationToken ct) =>
        await db.SaleOrders
            .AsNoTracking()
            .SelectMany(o => o.Documents)
            .Where(d => d.LocationId == locationId && d.State == DocumentState.Queued)
            .OrderBy(d => d.Number)
            .FirstOrDefaultAsync(ct) ??
        await db.SaleOrders
            .AsNoTracking()
            .SelectMany(o => o.Documents)
            .Where(d => d.LocationId == locationId && d.NextStatus != null)
            .OrderBy(d => d.NextStatusAt)
            .FirstOrDefaultAsync(ct);

    /// <summary>The sales a location's figures count that Inventory has not been told of.</summary>
    public async Task<IReadOnlyList<CountedSale>> CountedAsync(
        Guid locationId,
        long through,
        DateTimeOffset closedBefore,
        CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        return
        [
            .. await connection.QueryAsync<CountedSale>(
                new CommandDefinition(
                    CountedSql,
                    new { LocationId = locationId, Through = through, ClosedBefore = closedBefore },
                    cancellationToken: ct))
        ];
    }
}
