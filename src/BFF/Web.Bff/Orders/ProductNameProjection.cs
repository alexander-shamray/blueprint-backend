// Removed with: Ordering
using System.Data;
using System.Text.Json;
using Common.Application;
using Common.Contracts.Catalog.V1;
using Dapper;
using Web.Bff.Persistence;

namespace Web.Bff.Orders;

/// <summary>The names a line resolves on read (E.6.10), from Catalog's <c>ProductPublished</c> and
/// <c>ProductRenamed</c>, each carrying the names whole (ADR-305).</summary>
/// <remarks>Public, because §6.2's scan is public-only.</remarks>
public sealed class ProductNameProjection(IDbConnectionFactory connections, ILogger<ProductNameProjection> log)
    : IIntegrationEventHandler<ProductPublished>, IIntegrationEventHandler<ProductRenamed>
{
    /// <summary>Guarded on <c>OccurredAt</c>, sound here alone: Catalog's one clock mints them in its writes'
    /// order (§10.7, ADR-075). An equal stamp rewrites: a republished publication carries the current names, so it
    /// fills the locales an older release left out. The locales change only with the row, in one transaction.</summary>
    private const string UpsertSql =
        """
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        MERGE bff.Products WITH (HOLDLOCK) AS target
        USING (SELECT ProductId = @ProductId) AS source
            ON target.ProductId = source.ProductId
        WHEN NOT MATCHED THEN
            INSERT (ProductId, Name, PublishedAt)
            VALUES (@ProductId, @Name, @OccurredAt)
        WHEN MATCHED AND target.PublishedAt <= @OccurredAt THEN
            UPDATE SET Name = @Name, PublishedAt = @OccurredAt;

        IF @@ROWCOUNT > 0
        BEGIN
            DELETE FROM bff.ProductNames WHERE ProductId = @ProductId;

            INSERT INTO bff.ProductNames (ProductId, Locale, Name)
            SELECT @ProductId, j.[key], j.[value]
            FROM OPENJSON(@Names) j;
        END;

        COMMIT;
        """;

    // CA1848 (ADR-019).
    private static readonly Action<ILogger, Guid, int, Exception?> NameDropped =
        LoggerMessage.Define<Guid, int>(
            LogLevel.Warning,
            new EventId(1, nameof(NameDropped)),
            "Product {ProductId}'s name is blank or longer than its column's {Width} characters; not written.");

    private static readonly Action<ILogger, Guid, Exception?> LocalisedNameDropped =
        LoggerMessage.Define<Guid>(
            LogLevel.Warning,
            new EventId(2, nameof(LocalisedNameDropped)),
            "Product {ProductId} has a locale or a localised name its columns cannot hold, or a locale twice; " +
            "that name is not written.");

    public Task HandleAsync(ProductPublished integrationEvent, CancellationToken ct) =>
        WriteAsync(
            integrationEvent.ProductId,
            integrationEvent.Name,
            integrationEvent.Names,
            integrationEvent.OccurredAt,
            ct);

    public Task HandleAsync(ProductRenamed integrationEvent, CancellationToken ct) =>
        WriteAsync(
            integrationEvent.ProductId,
            integrationEvent.Name,
            integrationEvent.Names,
            integrationEvent.OccurredAt,
            ct);

    private async Task WriteAsync(
        Guid productId,
        string name,
        IReadOnlyDictionary<string, string>? names,
        DateTimeOffset occurredAt,
        CancellationToken ct)
    {
        // A line with no name reads productName null (E.6.10), which beats an endpoint stalled on one message.
        if (!Fits(name, ProjectionLimits.ProductNameMaxLength))
        {
            NameDropped(log, productId, ProjectionLimits.ProductNameMaxLength, null);
            return;
        }

        // One locale that cannot be stored costs that locale alone, which reads as a locale with no name of its own.
        Dictionary<string, string> stored = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string locale, string localised) in names ?? new Dictionary<string, string>())
        {
            if (!Fits(locale, ProjectionLimits.LocaleMaxLength) ||
                !Fits(localised, ProjectionLimits.ProductNameMaxLength) ||
                !stored.TryAdd(locale, localised))
            {
                LocalisedNameDropped(log, productId, null);
            }
        }

        using IDbConnection connection = connections.Create();

        await connection.ExecuteAsync(
            new CommandDefinition(
                UpsertSql,
                new
                {
                    ProductId = productId,
                    Name = name,
                    OccurredAt = occurredAt,
                    Names = JsonSerializer.Serialize(stored)
                },
                cancellationToken: ct));
    }

    private static bool Fits(string? value, int width) => !string.IsNullOrWhiteSpace(value) && value.Length <= width;
}
