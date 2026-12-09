using System.Data;
using Catalog.Application.Products.GetProduct;
using Common.Application;
using Common.Contracts.Inventory.V1;
using Common.Domain;
using Dapper;
using V2 = Common.Contracts.Inventory.V2;

namespace Catalog.Infrastructure.Projections;

/// <summary>A level with an OccurredAt watermark, so a stale or redelivered level changes nothing (§9.4).</summary>
/// <remarks>
/// Public, since §6.2's scan skips internal types; on its own connection, since §6.6 and §7.5 keep a
/// projection out of the write transaction.
/// </remarks>
public sealed class StockLevelProjection(IDbConnectionFactory connections, IProductReadCache cache)
    : IIntegrationEventHandler<StockLevelChanged>,
      IIntegrationEventHandler<V2.StockLevelChanged>
{
    // HOLDLOCK, or two first deliveries both take NOT MATCHED; the guard is strict, as §6.6's price upsert's is.
    private const string UpsertSql =
        """
        MERGE catalog.StockLevels WITH (HOLDLOCK) AS target
        USING (SELECT ProductId = @ProductId) AS source
            ON target.ProductId = source.ProductId
        WHEN NOT MATCHED THEN
            INSERT (ProductId, QuantityAvailable, AsOf)
            VALUES (@ProductId, @QuantityAvailable, @OccurredAt)
        WHEN MATCHED AND target.AsOf < @OccurredAt THEN
            UPDATE SET QuantityAvailable = @QuantityAvailable, AsOf = @OccurredAt;
        """;

    public Task HandleAsync(StockLevelChanged integrationEvent, CancellationToken ct) =>
        UpsertAsync(
            integrationEvent.ProductId,
            integrationEvent.QuantityAvailable,
            integrationEvent.OccurredAt,
            ct);

    public Task HandleAsync(V2.StockLevelChanged integrationEvent, CancellationToken ct) =>
        UpsertAsync(
            integrationEvent.ProductId,
            Exact(integrationEvent.QuantityAvailable),
            integrationEvent.OccurredAt,
            ct);

    // The column holds this many places and would round a finer one without a word, so §9.8's error queue
    // takes it, as ReserveStockV2Mapper's refusal does (ADR-282).
    private static decimal Exact(decimal quantity) =>
        decimal.Round(quantity, UnitsOfMeasure.MaxDecimalPlaces) == quantity
            ? quantity
            : throw new ContractMappingException(
                $"A quantity of {quantity} on {nameof(V2.StockLevelChanged)}, finer than any unit allows.");

    private async Task UpsertAsync(
        Guid productId,
        decimal quantityAvailable,
        DateTimeOffset occurredAt,
        CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        await connection.ExecuteAsync(
            new CommandDefinition(
                UpsertSql,
                new { ProductId = productId, QuantityAvailable = quantityAvailable, OccurredAt = occurredAt },
                cancellationToken: ct));

        // After the upsert in this one handler, so no read refills the cache from the old row (§8.4's ordering
        // question); a redelivery whose MERGE changed nothing still drops the key, which is what retries a lost drop.
        await cache.InvalidateAsync(productId, ct);
    }
}
