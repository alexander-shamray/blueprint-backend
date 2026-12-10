using Catalog.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Catalog.Migrator;

/// <summary>ADR-090's republish: the facts Catalog still holds for each product, restaged on the Broker lane.</summary>
/// <remarks>
/// SQL through the migration's own context, since §4.2 keeps the migrator off Application and Domain. A row
/// keeps the event's <c>OccurredAt</c> for Ordering's guards (§6.6) and has a fresh <c>MessageId</c> (§9.5).
/// </remarks>
public sealed class CatalogRepublisher(
    CatalogDbContext db,
    ILogger<CatalogRepublisher> logger,
    RepublishRequest request)
{
    // The persisted names MessageTypeMap gives the V1 contracts (§9.4), whose assembly the migrator cannot see.
    private const string ProductPublished = "Common.Contracts.Catalog.V1.ProductPublished";

    private const string PriceChanged = "Common.Contracts.Catalog.V1.PriceChanged";

    private const string ProductDiscontinued = "Common.Contracts.Catalog.V1.ProductDiscontinued";

    private const string ProductIdentifiersChanged = "Common.Contracts.Catalog.V1.ProductIdentifiersChanged";

    private const string ProductSuspended = "Common.Contracts.Catalog.V1.ProductSuspended";

    private const string ProductResumed = "Common.Contracts.Catalog.V1.ProductResumed";

    private const string ProductRenamed = "Common.Contracts.Catalog.V1.ProductRenamed";

    // ProductStatus's persisted name, on the same terms: a draft raised no event, so none is restaged (ADR-292).
    private const string Published = "Published";

    private static readonly Action<ILogger, int, int, Exception?> Staged =
        LoggerMessage.Define<int, int>(
            LogLevel.Information,
            new EventId(1, nameof(Staged)),
            "Republished {Products} product(s) as {Rows} outbox row(s); the dispatcher delivers them from here.");

    private static readonly Action<ILogger, Guid, Exception?> NoSuchProduct =
        LoggerMessage.Define<Guid>(
            LogLevel.Error,
            new EventId(2, nameof(NoSuchProduct)),
            "No published product {ProductId} to republish. The job exits non-zero.");

    private static readonly Action<ILogger, Exception?> Failed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(3, nameof(Failed)),
            "The republish failed and staged nothing. The job exits non-zero.");

    /// <returns>0 once every matching product is staged; 1 if the id named none published, or it threw.</returns>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        // The run's own clock for the rows, so §13.7's age measures this backlog and not the products' ages.
        DateTimeOffset now = TimeProvider.System.GetUtcNow();
        bool all = request.Id is null;
        Guid id = request.Id ?? Guid.Empty;

        try
        {
            IExecutionStrategy strategy = db.Database.CreateExecutionStrategy();

            // One transaction, retried whole, so a product is never announced by some of its rows and not the rest.
            (int products, int rows) = await strategy.ExecuteAsync(
                async token =>
                {
                    await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(token);

                    int published = await StagePublishedAsync(all, id, now, token);
                    int repriced = await StagePriceChangedAsync(all, id, now, token);
                    int identified = await StageIdentifiersChangedAsync(all, id, now, token);
                    int renamed = await StageRenamedAsync(all, id, now, token);
                    int withdrawn = await StageDiscontinuedAsync(all, id, now, token);
                    int marked = await StageSuspensionAsync(all, id, now, token);

                    await transaction.CommitAsync(token);
                    return (published, published + repriced + identified + renamed + withdrawn + marked);
                },
                ct);

            if (products == 0 && !all)
            {
                NoSuchProduct(logger, id, null);
                return 1;
            }

            Staged(logger, products, rows, null);
            return 0;
        }
        catch (Exception ex)
        {
            // Broad on purpose: an escaped exception would exit without the sentence an operator needs.
            Failed(logger, ex);
            return 1;
        }
    }

    // Every published product gets this row; it carries the price, identifiers and names it has now, stamped as it
    // was published, and a newer row in Ordering wins over it (§6.6's strict comparison).
    private Task<int> StagePublishedAsync(bool all, Guid id, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO catalog.OutboxMessages
                (MessageId, CorrelationId, MessageType, Payload, Lane, OccurredAt, Attempts)
            SELECT
                p.MessageId,
                p.Id,
                {ProductPublished},
                (
                    SELECT
                        MessageId         = p.MessageId,
                        CorrelationId     = p.Id,
                        OccurredAt        = p.PublishedAt,
                        ProductId         = p.Id,
                        Name              = p.Name,
                        ThumbnailUrl      = p.ThumbnailUrl,
                        Amount            = p.PriceAmount,
                        Currency          = p.PriceCurrency,
                        Unit              = p.Unit,
                        QuantityStep      = p.QuantityStep,
                        QuantityTolerance = p.QuantityTolerance,
                        ExternalId        = p.ExternalId,
                        Barcodes          = JSON_QUERY(p.Barcodes),
                        Names             = JSON_QUERY(p.Names)
                    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES
                ),
                'Broker',
                {now},
                0
            FROM (
                SELECT
                    MessageId = NEWID(),
                    q.Id,
                    q.Name,
                    q.ThumbnailUrl,
                    q.PriceAmount,
                    q.PriceCurrency,
                    q.PublishedAt,
                    q.Unit,
                    q.QuantityStep,
                    q.QuantityTolerance,
                    q.ExternalId,
                    b.Barcodes,
                    n.Names
                FROM catalog.Products q
                CROSS APPLY (
                    SELECT Barcodes = CONCAT(
                        N'[',
                        STRING_AGG(CONVERT(nvarchar(max), CONCAT(N'"', STRING_ESCAPE(c.Barcode, 'json'), N'"')), N',')
                            WITHIN GROUP (ORDER BY c.Barcode),
                        N']')
                    FROM catalog.ProductBarcodes c
                    WHERE c.ProductId = q.Id
                ) AS b
                CROSS APPLY (
                    -- NCHAR, since a brace in this string would be an interpolation.
                    SELECT Names = CONCAT(
                        NCHAR(123),
                        STRING_AGG(
                            CONVERT(
                                nvarchar(max),
                                CONCAT(
                                    N'"',
                                    STRING_ESCAPE(l.Locale, 'json'),
                                    N'":"',
                                    STRING_ESCAPE(l.Name, 'json'),
                                    N'"')),
                            N',')
                            WITHIN GROUP (ORDER BY l.Locale),
                        NCHAR(125))
                    FROM catalog.ProductLocalisations l
                    WHERE l.ProductId = q.Id
                ) AS n
                WHERE ({all} = 1 OR q.Id = {id})
                    AND q.Status = {Published}
            ) AS p;
            """,
            ct);

    // Stamped as the product's newest event, which may be a change of its identifiers: the price stands at that time
    // too. A withdrawn product's is its withdrawal, so the price it had before is not kept and not needed (ADR-283).
    private Task<int> StagePriceChangedAsync(bool all, Guid id, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO catalog.OutboxMessages
                (MessageId, CorrelationId, MessageType, Payload, Lane, OccurredAt, Attempts)
            SELECT
                p.MessageId,
                p.Id,
                {PriceChanged},
                (
                    SELECT
                        MessageId     = p.MessageId,
                        CorrelationId = p.Id,
                        OccurredAt    = p.LastEventAt,
                        ProductId     = p.Id,
                        Amount        = p.PriceAmount,
                        Currency      = p.PriceCurrency
                    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES
                ),
                'Broker',
                {now},
                0
            FROM (
                SELECT MessageId = NEWID(), Id, PriceAmount, PriceCurrency, LastEventAt
                FROM catalog.Products
                WHERE ({all} = 1 OR Id = {id})
                    AND Status = {Published}
                    AND WithdrawnAt IS NULL
                    AND LastEventAt > PublishedAt
            ) AS p;
            """,
            ct);

    // On the price change's terms, so a consumer that missed the event itself is given a stamp it has not passed.
    private Task<int> StageIdentifiersChangedAsync(bool all, Guid id, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO catalog.OutboxMessages
                (MessageId, CorrelationId, MessageType, Payload, Lane, OccurredAt, Attempts)
            SELECT
                p.MessageId,
                p.Id,
                {ProductIdentifiersChanged},
                (
                    SELECT
                        MessageId     = p.MessageId,
                        CorrelationId = p.Id,
                        OccurredAt    = p.LastEventAt,
                        ProductId     = p.Id,
                        ExternalId    = p.ExternalId,
                        Barcodes      = JSON_QUERY(p.Barcodes)
                    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES
                ),
                'Broker',
                {now},
                0
            FROM (
                SELECT MessageId = NEWID(), q.Id, q.LastEventAt, q.ExternalId, b.Barcodes
                FROM catalog.Products q
                CROSS APPLY (
                    SELECT Barcodes = CONCAT(
                        N'[',
                        STRING_AGG(CONVERT(nvarchar(max), CONCAT(N'"', STRING_ESCAPE(c.Barcode, 'json'), N'"')), N',')
                            WITHIN GROUP (ORDER BY c.Barcode),
                        N']')
                    FROM catalog.ProductBarcodes c
                    WHERE c.ProductId = q.Id
                ) AS b
                WHERE ({all} = 1 OR q.Id = {id})
                    AND q.Status = {Published}
                    AND q.WithdrawnAt IS NULL
                    AND q.LastEventAt > q.PublishedAt
            ) AS p;
            """,
            ct);

    // On the same terms again, with the names the product has now (ADR-304).
    private Task<int> StageRenamedAsync(bool all, Guid id, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO catalog.OutboxMessages
                (MessageId, CorrelationId, MessageType, Payload, Lane, OccurredAt, Attempts)
            SELECT
                p.MessageId,
                p.Id,
                {ProductRenamed},
                (
                    SELECT
                        MessageId     = p.MessageId,
                        CorrelationId = p.Id,
                        OccurredAt    = p.LastEventAt,
                        ProductId     = p.Id,
                        Name          = p.Name,
                        Names         = JSON_QUERY(p.Names)
                    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES
                ),
                'Broker',
                {now},
                0
            FROM (
                SELECT MessageId = NEWID(), q.Id, q.LastEventAt, q.Name, n.Names
                FROM catalog.Products q
                CROSS APPLY (
                    -- NCHAR, as the publication's statement has it; no localisation gives an empty object.
                    SELECT Names = CONCAT(
                        NCHAR(123),
                        STRING_AGG(
                            CONVERT(
                                nvarchar(max),
                                CONCAT(
                                    N'"',
                                    STRING_ESCAPE(l.Locale, 'json'),
                                    N'":"',
                                    STRING_ESCAPE(l.Name, 'json'),
                                    N'"')),
                            N',')
                            WITHIN GROUP (ORDER BY l.Locale),
                        NCHAR(125))
                    FROM catalog.ProductLocalisations l
                    WHERE l.ProductId = q.Id
                ) AS n
                WHERE ({all} = 1 OR q.Id = {id})
                    AND q.Status = {Published}
                    AND q.WithdrawnAt IS NULL
                    AND q.LastEventAt > q.PublishedAt
            ) AS p;
            """,
            ct);

    private Task<int> StageDiscontinuedAsync(bool all, Guid id, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO catalog.OutboxMessages
                (MessageId, CorrelationId, MessageType, Payload, Lane, OccurredAt, Attempts)
            SELECT
                p.MessageId,
                p.Id,
                {ProductDiscontinued},
                (
                    SELECT
                        MessageId     = p.MessageId,
                        CorrelationId = p.Id,
                        OccurredAt    = p.WithdrawnAt,
                        ProductId     = p.Id
                    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES
                ),
                'Broker',
                {now},
                0
            FROM (
                SELECT MessageId = NEWID(), Id, WithdrawnAt
                FROM catalog.Products
                WHERE ({all} = 1 OR Id = {id})
                    AND Status = {Published}
                    AND WithdrawnAt IS NOT NULL
            ) AS p;
            """,
            ct);

    // The product's current mark at the stamp of its newest change, which ADR-291 has Ordering keep: suspended now,
    // or resumed once and for sale now. A product never suspended has no mark to restore.
    private Task<int> StageSuspensionAsync(bool all, Guid id, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO catalog.OutboxMessages
                (MessageId, CorrelationId, MessageType, Payload, Lane, OccurredAt, Attempts)
            SELECT
                p.MessageId,
                p.Id,
                CASE WHEN p.Suspended = 1 THEN {ProductSuspended} ELSE {ProductResumed} END,
                (
                    SELECT
                        MessageId     = p.MessageId,
                        CorrelationId = p.Id,
                        OccurredAt    = p.SuspensionChangedAt,
                        ProductId     = p.Id
                    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES
                ),
                'Broker',
                {now},
                0
            FROM (
                SELECT
                    MessageId = NEWID(),
                    Id,
                    SuspensionChangedAt,
                    Suspended = CASE WHEN SuspendedBySource = 1 OR SuspendedByOperator = 1 THEN 1 ELSE 0 END
                FROM catalog.Products
                WHERE ({all} = 1 OR Id = {id})
                    AND Status = {Published}
                    AND SuspensionChangedAt IS NOT NULL
            ) AS p;
            """,
            ct);
}
