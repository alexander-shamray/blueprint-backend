using System.Text.Json;
using Common.Application;
using Exchange.Application.Journal;
using Exchange.Application.Neighbours;
using Exchange.Domain.Flows;

namespace Exchange.Infrastructure.Persistence;

/// <summary>The journal and the map of products as statements over a page's rows at once, in its transaction.</summary>
/// <remarks>Tables and not aggregates, as one page writes many rows and §6.3 admits one aggregate (ADR-368).</remarks>
internal sealed class SqlImportJournal(IUnitOfWork unit) : IImportJournal
{
    private const string AcceptedSql =
        $"""
        DELETE r
        FROM exchange.Refusals r
        INNER JOIN OPENJSON(@Accepted) WITH (
            Subject nvarchar(64),
            Batch   nvarchar(64)
        ) a
            ON r.Subject = a.Subject COLLATE {Collations.Ordinal}
            AND r.Batch = a.Batch COLLATE {Collations.Ordinal}
        WHERE r.Flow = @Flow;
        """;

    private const string RefusedSql =
        $"""
        DECLARE @Rows TABLE (
            Id      uniqueidentifier NOT NULL,
            Subject nvarchar(64) COLLATE {Collations.Ordinal} NOT NULL,
            Batch   nvarchar(64) COLLATE {Collations.Ordinal} NOT NULL,
            Reason  nvarchar(100) NOT NULL,
            Message nvarchar(400) NULL,
            PRIMARY KEY (Subject, Batch)
        );

        INSERT INTO @Rows (Id, Subject, Batch, Reason, Message)
        SELECT j.Id, j.Subject, j.Batch, j.Reason, j.Message
        FROM OPENJSON(@Refused) WITH (
            Id      uniqueidentifier,
            Subject nvarchar(64),
            Batch   nvarchar(64),
            Reason  nvarchar(100),
            Message nvarchar(400)
        ) j;

        UPDATE r
        SET
            Reason     = n.Reason,
            Message    = n.Message,
            LastSeenAt = @Now,
            SeenCount  = r.SeenCount + 1
        FROM exchange.Refusals r
        INNER JOIN @Rows n
            ON n.Subject = r.Subject
            AND n.Batch = r.Batch
        WHERE r.Flow = @Flow;

        INSERT INTO exchange.Refusals (Id, Flow, Subject, Batch, Reason, Message, FirstSeenAt, LastSeenAt, SeenCount)
        SELECT n.Id, @Flow, n.Subject, n.Batch, n.Reason, n.Message, @Now, @Now, 1
        FROM @Rows n
        WHERE NOT EXISTS (
            SELECT 1
            FROM exchange.Refusals r
            WHERE r.Flow = @Flow
                AND r.Subject = n.Subject
                AND r.Batch = n.Batch);
        """;

    private const string UnseenSql =
        """
        DELETE FROM exchange.Refusals
        WHERE Flow = @Flow
            AND LastSeenAt < @Since;
        """;

    private const string ProductsSql =
        $"""
        DECLARE @Rows TABLE (
            ExternalId          nvarchar(64) COLLATE {Collations.Ordinal} NOT NULL PRIMARY KEY,
            ProductId           uniqueidentifier NOT NULL,
            ShelfLifeMarginDays int NOT NULL
        );

        INSERT INTO @Rows (ExternalId, ProductId, ShelfLifeMarginDays)
        SELECT j.ExternalId, j.ProductId, j.ShelfLifeMarginDays
        FROM OPENJSON(@Products) WITH (
            ExternalId          nvarchar(64),
            ProductId           uniqueidentifier,
            ShelfLifeMarginDays int
        ) j;

        UPDATE p
        SET
            ProductId           = n.ProductId,
            ShelfLifeMarginDays = n.ShelfLifeMarginDays
        FROM exchange.KnownProducts p
        INNER JOIN @Rows n
            ON n.ExternalId = p.ExternalId;

        INSERT INTO exchange.KnownProducts (ExternalId, ProductId, ShelfLifeMarginDays)
        SELECT n.ExternalId, n.ProductId, n.ShelfLifeMarginDays
        FROM @Rows n
        WHERE NOT EXISTS (
            SELECT 1
            FROM exchange.KnownProducts p
            WHERE p.ExternalId = n.ExternalId);
        """;

    public async Task WriteAsync(
        FlowKey flow,
        IReadOnlyList<JournalEntry> refused,
        IReadOnlyList<JournalKey> accepted,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (accepted.Count > 0)
        {
            await unit.ExecuteRawAsync(
                AcceptedSql,
                new { Flow = flow.Value, Accepted = JsonSerializer.Serialize(accepted) },
                ct);
        }

        if (refused.Count == 0)
            return;

        var rows = refused.Select(entry => new
        {
            Id = Guid.CreateVersion7(),
            entry.Key.Subject,
            entry.Key.Batch,
            Reason = Clip(entry.Reason, JournalEntry.MaxReasonLength),
            Message = Clip(entry.Message, JournalEntry.MaxMessageLength)
        });
        await unit.ExecuteRawAsync(
            RefusedSql,
            new { Flow = flow.Value, Now = now, Refused = JsonSerializer.Serialize(rows) },
            ct);
    }

    public Task RemoveUnseenAsync(FlowKey flow, DateTimeOffset since, CancellationToken ct) =>
        unit.ExecuteRawAsync(UnseenSql, new { Flow = flow.Value, Since = since }, ct);

    public Task KeepAsync(IReadOnlyList<KnownProduct> products, CancellationToken ct) =>
        products.Count == 0
            ? Task.CompletedTask
            : unit.ExecuteRawAsync(
                ProductsSql,
                new { Products = JsonSerializer.Serialize(products.DistinctBy(p => p.ExternalId)) },
                ct);

    // An owner's message is its own to word, and a longer one would fail the page it is about.
    private static string? Clip(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..maxLength];
}
