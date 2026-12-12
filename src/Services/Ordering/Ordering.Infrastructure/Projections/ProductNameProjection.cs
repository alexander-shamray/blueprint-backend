using System.Data;
using Common.Application;
using Common.Contracts.Catalog.V1;
using Dapper;
using Microsoft.Extensions.Logging;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure.Projections;

/// <summary>The product names the packing reads show and search, from the two events carrying one (ADR-333).</summary>
/// <remarks>Public, because §6.2's scan is public-only.</remarks>
public sealed class ProductNameProjection(IDbConnectionFactory connections, ILogger<ProductNameProjection> log)
    : IIntegrationEventHandler<ProductPublished>, IIntegrationEventHandler<ProductRenamed>
{
    /// <summary>One guard for both events, which ride separate queues: ADR-075's stamps order them.</summary>
    private const string UpsertSql =
        """
        MERGE ordering.Products WITH (HOLDLOCK) AS target
        USING (SELECT ProductId = @ProductId) AS source
            ON target.ProductId = source.ProductId
        WHEN NOT MATCHED THEN
            INSERT (ProductId, Name, NamedAt)
            VALUES (@ProductId, @Name, @OccurredAt)
        WHEN MATCHED AND target.NamedAt < @OccurredAt THEN
            UPDATE SET Name = @Name, NamedAt = @OccurredAt;
        """;

    // CA1848 (ADR-019).
    private static readonly Action<ILogger, Guid, int, Exception?> NameDropped =
        LoggerMessage.Define<Guid, int>(
            LogLevel.Warning,
            new EventId(1, nameof(NameDropped)),
            "Product {ProductId}'s name is blank or longer than its column's {Width} characters; not written.");

    public Task HandleAsync(ProductPublished integrationEvent, CancellationToken ct) =>
        WriteAsync(integrationEvent.ProductId, integrationEvent.Name, integrationEvent.OccurredAt, ct);

    public Task HandleAsync(ProductRenamed integrationEvent, CancellationToken ct) =>
        WriteAsync(integrationEvent.ProductId, integrationEvent.Name, integrationEvent.OccurredAt, ct);

    private async Task WriteAsync(Guid productId, string name, DateTimeOffset occurredAt, CancellationToken ct)
    {
        // Dropped rather than refused: a publication's price rides the same message, and a name must not hold it.
        if (string.IsNullOrWhiteSpace(name) || name.Length > ProductName.MaxLength)
        {
            NameDropped(log, productId, ProductName.MaxLength, null);
            return;
        }

        using IDbConnection connection = connections.Create();

        await connection.ExecuteAsync(
            new CommandDefinition(
                UpsertSql,
                new { ProductId = productId, Name = name, OccurredAt = occurredAt },
                cancellationToken: ct));
    }
}
