using System.Data;
using Common.Application;
using Dapper;
using Inventory.Application.Reservations;
using Inventory.Domain.Stock.Events;
using Microsoft.Extensions.Logging;

namespace Inventory.Infrastructure.Projections;

/// <summary>§13.3's claim per product an import left short: flip and read in one statement, then count.</summary>
public sealed class ImportShortfallProjection(
    IDbConnectionFactory connections,
    InventoryMetrics metrics,
    ILogger<ImportShortfallProjection> log)
    : IProjectionHandler<ImportShortfallDomainEvent>
{
    private const string ClaimSql =
        """
        UPDATE inventory.LocationStocks
        SET ShortfallCounted = 1
        OUTPUT inserted.Shortfall
        WHERE ProductId = @ProductId
            AND LocationId = @LocationId
            AND Shortfall > 0
            AND ShortfallCounted = 0;
        """;

    private static readonly Action<ILogger, Guid, decimal, Guid, Exception?> Short =
        LoggerMessage.Define<Guid, decimal, Guid>(
            LogLevel.Warning,
            new EventId(1, nameof(Short)),
            "The import at location {LocationId} left it {Quantity} short of what it has committed of product " +
            "{ProductId} (ADR-332).");

    public async Task HandleAsync(ImportShortfallDomainEvent domainEvent, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();
        decimal? claimed = await connection.QuerySingleOrDefaultAsync<decimal?>(
            new CommandDefinition(
                ClaimSql,
                new { ProductId = domainEvent.ProductId.Value, LocationId = domainEvent.LocationId.Value },
                cancellationToken: ct));

        if (claimed is null)
            return;

        Short(log, domainEvent.LocationId.Value, claimed.Value, domainEvent.ProductId.Value, null);
        metrics.ImportShortfall();
    }
}
