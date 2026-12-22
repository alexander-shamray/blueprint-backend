using System.Data;
using System.Text.Json;
using Common.Application;
using Common.Contracts.Catalog.V1;
using Dapper;
using Microsoft.Extensions.Logging;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure.Projections;

/// <summary>The barcodes the packer's product search matches, from the two events stating them (ADR-360).</summary>
/// <remarks>Public, because §6.2's scan is public-only.</remarks>
public sealed class ProductBarcodeProjection(
    IDbConnectionFactory connections,
    ILogger<ProductBarcodeProjection> log)
    : IIntegrationEventHandler<ProductPublished>, IIntegrationEventHandler<ProductIdentifiersChanged>
{
    private const string ReplaceSql =
        """
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        -- First, so two events of one product take turns on its stamp. Strict,
        -- as the price upsert's guard is: ADR-075's stamps order the two
        -- queues' events, and a tie is a redelivery.
        MERGE ordering.ProductBarcodeStamps WITH (HOLDLOCK) AS target
        USING (SELECT ProductId = @ProductId) AS source
            ON target.ProductId = source.ProductId
        WHEN NOT MATCHED THEN
            INSERT (ProductId, StatedAt)
            VALUES (@ProductId, @OccurredAt)
        WHEN MATCHED AND target.StatedAt < @OccurredAt THEN
            UPDATE SET StatedAt = @OccurredAt;

        IF @@ROWCOUNT > 0
        BEGIN
            DELETE FROM ordering.ProductBarcodes
            WHERE ProductId = @ProductId;

            INSERT INTO ordering.ProductBarcodes (ProductId, Barcode)
            SELECT @ProductId, b.Barcode
            FROM OPENJSON(@Barcodes)
                WITH (Barcode nvarchar(64) '$') b;
        END;

        COMMIT;
        """;

    // CA1848 (ADR-019).
    private static readonly Action<ILogger, Guid, int, int, Exception?> BarcodesDropped =
        LoggerMessage.Define<Guid, int, int>(
            LogLevel.Warning,
            new EventId(1, nameof(BarcodesDropped)),
            "Product {ProductId} has {Count} barcodes blank or longer than their column's {Width} characters; " +
            "not written.");

    /// <summary>Absent is a publisher older than the member, which says nothing, so it writes nothing.</summary>
    public Task HandleAsync(ProductPublished integrationEvent, CancellationToken ct) =>
        integrationEvent.Barcodes is { } barcodes
            ? ReplaceAsync(integrationEvent.ProductId, barcodes, integrationEvent.OccurredAt, ct)
            : Task.CompletedTask;

    public Task HandleAsync(ProductIdentifiersChanged integrationEvent, CancellationToken ct) =>
        ReplaceAsync(integrationEvent.ProductId, integrationEvent.Barcodes, integrationEvent.OccurredAt, ct);

    private async Task ReplaceAsync(
        Guid productId,
        IReadOnlyList<string> barcodes,
        DateTimeOffset occurredAt,
        CancellationToken ct)
    {
        // Dropped rather than refused: a publication's price rides the same message, and a barcode must not hold it.
        string[] storable =
        [
            .. barcodes.Where(b => !string.IsNullOrWhiteSpace(b) && b.Length <= ProductBarcode.MaxLength)
        ];
        if (storable.Length < barcodes.Count)
            BarcodesDropped(log, productId, barcodes.Count - storable.Length, ProductBarcode.MaxLength, null);

        using IDbConnection connection = connections.Create();

        await connection.ExecuteAsync(
            new CommandDefinition(
                ReplaceSql,
                new
                {
                    ProductId = productId,
                    Barcodes = JsonSerializer.Serialize(storable.Distinct(StringComparer.Ordinal)),
                    OccurredAt = occurredAt
                },
                cancellationToken: ct));
    }
}
