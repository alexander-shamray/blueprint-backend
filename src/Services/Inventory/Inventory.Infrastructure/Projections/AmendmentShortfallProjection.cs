using System.Data;
using Common.Application;
using Dapper;
using Inventory.Application.Reservations;
using Inventory.Domain.Reservations.Events;
using Microsoft.Extensions.Logging;

namespace Inventory.Infrastructure.Projections;

/// <summary>§13.3's claim per short line of a revision: flip and read in one statement, count what flipped.</summary>
public sealed class AmendmentShortfallProjection(
    IDbConnectionFactory connections,
    InventoryMetrics metrics,
    ILogger<AmendmentShortfallProjection> log)
    : IProjectionHandler<AmendmentShortfallDomainEvent>
{
    private const string ClaimSql =
        """
        UPDATE inventory.ReservationShortfalls
        SET Counted = 1
        OUTPUT inserted.ProductId, inserted.Quantity
        WHERE OrderId = @OrderId
            AND Revision = @Revision
            AND Counted = 0;
        """;

    private static readonly Action<ILogger, Guid, int, decimal, Guid, Exception?> Short =
        LoggerMessage.Define<Guid, int, decimal, Guid>(
            LogLevel.Warning,
            new EventId(1, nameof(Short)),
            "Order {OrderId}'s revision {Revision} packed {Quantity} of product {ProductId} beyond what its " +
            "location had free: the count there is wrong (ADR-320).");

    private sealed record ClaimedRow
    {
        public Guid ProductId { get; init; }
        public decimal Quantity { get; init; }
    }

    public async Task HandleAsync(AmendmentShortfallDomainEvent domainEvent, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();
        IEnumerable<ClaimedRow> claimed = await connection.QueryAsync<ClaimedRow>(
            new CommandDefinition(
                ClaimSql,
                new { OrderId = domainEvent.OrderId.Value, domainEvent.Revision },
                cancellationToken: ct));

        foreach (ClaimedRow row in claimed)
        {
            Short(log, domainEvent.OrderId.Value, domainEvent.Revision, row.Quantity, row.ProductId, null);
            metrics.Shortfall();
        }
    }
}
