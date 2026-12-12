using System.Data.Common;
using System.Text.Json;
using Dapper;
using Inventory.Application.Reservations;
using Inventory.Application.Stock;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;

namespace Inventory.Infrastructure.Persistence;

/// <summary>ADR-332's import: the orders a page settles, its location and its products, held in that order.</summary>
/// <remarks>
/// Set by set rather than through the aggregates, since one page settles many reservations and §6.3 admits one modified
/// aggregate a transaction; each reservation is held as <c>GetForUpdateAsync</c> holds it.
/// </remarks>
internal sealed partial class SqlStockLedger
{
    private static readonly string LockOrdersSql = LockEach("inventory.Reservations", "OrderId");

    private static readonly string LockProductsSql = LockEach("inventory.StockItems", "ProductId");

    // The write is the lock, as the flag's is. Capped at now, so a source's fast clock cannot make old figures fresh.
    private const string ConfirmSql =
        """
        UPDATE inventory.Locations
        SET StockAsOf = CASE WHEN @AsOf < SYSDATETIMEOFFSET() THEN @AsOf ELSE SYSDATETIMEOFFSET() END
        OUTPUT inserted.StockSource
        WHERE Id = @LocationId;
        """;

    private const string Batches =
        """
        OPENJSON(@Batches) WITH (
            Place int,
            ProductId uniqueidentifier,
            BatchCode nvarchar(64),
            OnHand decimal(19, 3),
            Expiry datetimeoffset(7),
            SellableUntil datetimeoffset(7)
        )
        """;

    private const string Settling =
        """
        inventory.ReservationLines rl
            INNER JOIN inventory.Reservations r
                ON r.OrderId = rl.OrderId
            INNER JOIN OPENJSON(@Orders) WITH (OrderId uniqueidentifier '$') o
                ON o.OrderId = rl.OrderId
        """;

    // Whether despatch has been heard of or not; a released order gave its own back (ADR-332).
    private const string Committed =
        "rl.LocationId = @LocationId AND rl.Settled = 0 AND r.Status IN (N'Reserved', N'Fulfilled')";

    // What a final page may move beyond its own records. Nothing but an import changes a batch here, and the location
    // is already held against another, so what is read before the products are locked stays true.
    private static readonly string EndProductsSql =
        $"""
        SELECT rl.ProductId
        FROM {Settling}
        WHERE {Committed}
        UNION
        SELECT b.ProductId
        FROM inventory.StockBatches b
        WHERE b.LocationId = @LocationId
            AND @SnapshotId IS NOT NULL
            AND b.OnHand <> 0
            AND (b.SnapshotId IS NULL OR b.SnapshotId <> @SnapshotId)
        UNION
        SELECT s.ProductId
        FROM inventory.LocationStocks s
        WHERE s.LocationId = @LocationId
            AND (s.Shortfall <> 0 OR s.Committed > {StockArithmetic.SellableOnHand});
        """;

    // Null where an enabled location has never held the product, so its first figure is announced even at nothing.
    private static readonly string PartsSql =
        $"""
        SELECT
            p.ProductId,
            Available = CASE
                WHEN l.Enabled = 0 THEN 0
                WHEN h.ProductId IS NULL THEN NULL
                ELSE {StockArithmetic.AvailableAt("p.ProductId", "@LocationId")}
            END,
            Level = {StockArithmetic.Available("p.ProductId")},
            Written = i.Available
        FROM OPENJSON(@Products) WITH (ProductId uniqueidentifier '$') p
            INNER JOIN inventory.Locations l
                ON l.Id = @LocationId
            LEFT JOIN inventory.LocationStocks h
                ON h.ProductId = p.ProductId
                    AND h.LocationId = l.Id
            LEFT JOIN inventory.StockItems i
                ON i.ProductId = p.ProductId;
        """;

    // A record is absolute, and where a page names a batch twice the later one stands. The hint here and FORCESEEK
    // below keep each write to the products held: a scan would lock another location's rows as it passed them.
    private const string ApplySql =
        $"""
        INSERT INTO inventory.StockItems (ProductId, Available, UpdatedAt)
        SELECT DISTINCT p.ProductId, 0, '0001-01-01T00:00:00+00:00'
        FROM {Batches} p
        WHERE NOT EXISTS (SELECT 1 FROM inventory.StockItems i WHERE i.ProductId = p.ProductId);

        INSERT INTO inventory.LocationStocks (ProductId, LocationId, Committed)
        SELECT DISTINCT p.ProductId, @LocationId, 0
        FROM {Batches} p
        WHERE NOT EXISTS (
            SELECT 1 FROM inventory.LocationStocks s WHERE s.ProductId = p.ProductId AND s.LocationId = @LocationId
        );

        WITH named AS (
            SELECT
                p.ProductId,
                p.BatchCode,
                p.OnHand,
                p.Expiry,
                p.SellableUntil,
                Newest = ROW_NUMBER() OVER (PARTITION BY p.ProductId, p.BatchCode ORDER BY p.Place DESC)
            FROM {Batches} p
        )
        MERGE inventory.StockBatches AS target
        USING (SELECT * FROM named WHERE Newest = 1) AS source
            ON target.ProductId = source.ProductId
                AND target.LocationId = @LocationId
                AND target.BatchCode = source.BatchCode
        WHEN MATCHED THEN
            UPDATE SET
                OnHand = source.OnHand,
                Expiry = source.Expiry,
                SellableUntil = source.SellableUntil,
                SnapshotId = COALESCE(@SnapshotId, target.SnapshotId)
        WHEN NOT MATCHED THEN
            INSERT (ProductId, LocationId, BatchCode, OnHand, Expiry, SellableUntil, SnapshotId)
            VALUES (
                source.ProductId,
                @LocationId,
                source.BatchCode,
                source.OnHand,
                source.Expiry,
                source.SellableUntil,
                @SnapshotId
            )
        OPTION (LOOP JOIN);
        """;

    private const string ZeroUnnamedSql =
        """
        UPDATE b
        SET OnHand = 0
        FROM OPENJSON(@Products) WITH (ProductId uniqueidentifier '$') p
            INNER JOIN inventory.StockBatches b WITH (FORCESEEK)
                ON b.ProductId = p.ProductId
                    AND b.LocationId = @LocationId
        WHERE b.OnHand <> 0
            AND (b.SnapshotId IS NULL OR b.SnapshotId <> @SnapshotId);
        """;

    private const string SettleSql =
        $"""
        UPDATE s
        SET Committed = s.Committed - t.Quantity
        OUTPUT inserted.ProductId, inserted.Committed
        FROM inventory.LocationStocks s WITH (FORCESEEK)
            INNER JOIN (
                SELECT rl.ProductId, Quantity = SUM(rl.Quantity)
                FROM {Settling}
                WHERE {Committed}
                GROUP BY rl.ProductId
            ) t
                ON t.ProductId = s.ProductId
        WHERE s.LocationId = @LocationId;
        """;

    // A released order's line too: it has given its commitment back, and a reinstatement must not take it again.
    private const string MarkSettledSql =
        $"""
        UPDATE rl
        SET Settled = 1
        FROM {Settling}
        WHERE rl.LocationId = @LocationId
            AND rl.Settled = 0
            AND r.Status IN (N'Reserved', N'Fulfilled', N'Released');
        """;

    // The claim is cleared with the shortfall, so the next one is counted again and one still open is not.
    private static readonly string ShortfallSql =
        $"""
        UPDATE s
        SET
            Shortfall = t.Short,
            ShortfallCounted = CASE WHEN t.Short > 0 THEN s.ShortfallCounted ELSE 0 END
        OUTPUT inserted.ProductId, deleted.Shortfall
        FROM inventory.LocationStocks s WITH (FORCESEEK)
            INNER JOIN OPENJSON(@Products) WITH (ProductId uniqueidentifier '$') p
                ON p.ProductId = s.ProductId
            CROSS APPLY (SELECT Sellable = {StockArithmetic.SellableOnHand}) f
            CROSS APPLY (
                SELECT Short = CASE WHEN s.Committed > f.Sellable THEN s.Committed - f.Sellable ELSE 0 END
            ) t
        WHERE s.LocationId = @LocationId
            AND s.Shortfall <> t.Short;
        """;

    private sealed record PartRow
    {
        public Guid ProductId { get; init; }
        public decimal? Available { get; init; }
        public decimal Level { get; init; }
        public decimal? Written { get; init; }
    }

    private sealed record SettledRow
    {
        public Guid ProductId { get; init; }
        public decimal Committed { get; init; }
    }

    // What the shortfall was, of a row where it has just changed.
    private sealed record ShortfallRow
    {
        public Guid ProductId { get; init; }
        public decimal Shortfall { get; init; }
    }

    public async Task<ImportOutcome> ImportAsync(ImportPage page, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();
        string orders = JsonSerializer.Serialize((page.End?.Settled ?? []).Select(o => o.Value).Order());

        // Reservations before the location, the order an amendment takes them in, so the two queue.
        if (page.End is not null)
            await ExecuteAsync(connection, transaction, LockOrdersSql, new { Keys = orders }, ct);

        StockSource? source = page.End is null
            ? await HoldLocationAsync(connection, transaction, page.Location, ct)
            : await ConfirmAsync(connection, transaction, page.Location, page.End.AsOf, ct);
        if (source != StockSource.External)
            return new ImportOutcome(source, [], []);

        IEnumerable<Guid> beyond = page.End is null
            ? []
            : await connection.QueryAsync<Guid>(
                new CommandDefinition(
                    EndProductsSql,
                    new { LocationId = page.Location.Value, page.SnapshotId, Orders = orders },
                    transaction,
                    cancellationToken: ct));

        // Ordered here, as RelevelAsync orders its products, so the locks are taken in the ledger's one order; one with
        // no row yet is held by its key range, which can still meet another writer's, and the victim retries (ADR-332).
        Guid[] products = [.. page.Batches.Select(b => b.ProductId.Value).Concat(beyond).Distinct().Order()];
        string keys = JsonSerializer.Serialize(products);
        var parameters = new
        {
            LocationId = page.Location.Value,
            page.SnapshotId,
            Orders = orders,
            Products = keys,
            Batches = Serialised(page.Batches)
        };

        await ExecuteAsync(connection, transaction, LockProductsSql, new { Keys = keys }, ct);
        Dictionary<Guid, PartRow> before = await PartsAsync(connection, transaction, parameters, ct);

        await ExecuteAsync(connection, transaction, ApplySql, parameters, ct);
        if (page.End is not null)
        {
            if (page.SnapshotId is not null)
                await ExecuteAsync(connection, transaction, ZeroUnnamedSql, parameters, ct);

            await SettleAsync(connection, transaction, page.Location, parameters, ct);
        }

        Dictionary<Guid, PartRow> after = await PartsAsync(connection, transaction, parameters, ct);

        // The row last written too: a batch that passed unswept counts in neither part, and once the page has re-dated
        // it the sweep no longer finds it (ADR-328).
        List<ReservedLevel> levels = [];
        foreach (Guid product in products.Where(p =>
                     before[p].Available != after[p].Available || after[p].Level != after[p].Written))
            levels.Add(await LevelAsync(connection, transaction, new ProductId(product), page.Location, ct));

        // Judged at the end of a read alone: an earlier page may lower a batch whose sale only the last one settles.
        IEnumerable<ShortfallRow> changed = page.End is null
            ? []
            : await connection.QueryAsync<ShortfallRow>(
                new CommandDefinition(ShortfallSql, parameters, transaction, cancellationToken: ct));

        return new ImportOutcome(
            source,
            levels,
            [.. changed.Where(s => s.Shortfall == 0).Select(s => new ProductId(s.ProductId))]);
    }

    private static string Serialised(IReadOnlyList<ImportedBatch> batches) =>
        JsonSerializer.Serialize(
            batches.Select((b, place) => new
            {
                Place = place,
                ProductId = b.ProductId.Value,
                b.BatchCode,
                b.OnHand,
                b.Expiry,
                b.SellableUntil
            }));

    private static async Task<StockSource?> ConfirmAsync(
        DbConnection connection,
        DbTransaction transaction,
        LocationId location,
        DateTimeOffset asOf,
        CancellationToken ct)
    {
        string? source = await connection.QuerySingleOrDefaultAsync<string>(
            new CommandDefinition(
                ConfirmSql,
                new { LocationId = location.Value, AsOf = asOf },
                transaction,
                cancellationToken: ct));

        return source is null ? null : Enum.Parse<StockSource>(source);
    }

    private static async Task SettleAsync(
        DbConnection connection,
        DbTransaction transaction,
        LocationId location,
        object parameters,
        CancellationToken ct)
    {
        IEnumerable<SettledRow> settled = await connection.QueryAsync<SettledRow>(
            new CommandDefinition(SettleSql, parameters, transaction, cancellationToken: ct));

        // FulfilAsync's fault: the ledger disagreeing with itself, which a retry will not fix and an answer would hide.
        if (settled.FirstOrDefault(s => s.Committed < 0) is { } fault)
        {
            throw new InvalidOperationException(
                $"Product {fault.ProductId} has less committed at {location} than the orders settled there hold.");
        }

        await ExecuteAsync(connection, transaction, MarkSettledSql, parameters, ct);
    }

    private static async Task<Dictionary<Guid, PartRow>> PartsAsync(
        DbConnection connection,
        DbTransaction transaction,
        object parameters,
        CancellationToken ct)
    {
        IEnumerable<PartRow> parts = await connection.QueryAsync<PartRow>(
            new CommandDefinition(PartsSql, parameters, transaction, cancellationToken: ct));

        return parts.ToDictionary(p => p.ProductId);
    }

    // One row at a time in the order given, held to the commit, in one round trip: a set's own order is the plan's.
    private static string LockEach(string table, string key) =>
        $"""
        DECLARE @queue TABLE (Place int NOT NULL PRIMARY KEY, Id uniqueidentifier NOT NULL);

        INSERT INTO @queue (Place, Id)
        SELECT CAST(k.[key] AS int), CAST(k.value AS uniqueidentifier)
        FROM OPENJSON(@Keys) k;

        DECLARE @place int = 0, @count int = (SELECT COUNT(*) FROM @queue), @id uniqueidentifier, @held bit;

        WHILE @place < @count
        BEGIN
            SELECT @id = Id FROM @queue WHERE Place = @place;
            SELECT @held = 1 FROM {table} WITH (UPDLOCK, HOLDLOCK) WHERE {key} = @id;
            SET @place += 1;
        END;
        """;
}
