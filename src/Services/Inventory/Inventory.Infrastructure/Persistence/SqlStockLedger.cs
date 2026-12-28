using System.Data.Common;
using System.Text.Json;
using Dapper;
using Inventory.Application.Reservations;
using Inventory.Application.Stock;
using Inventory.Domain.Locations;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Inventory.Infrastructure.Persistence;

/// <summary>
/// §7.3's pessimistic statements. Each product statement runs under its product's <c>StockItems</c> row lock, taken in
/// ProductId order before anything is written, so the lock orders a product's changes and its stamp orders its events
/// (ADR-318). A location's hold or flag write comes before any product's lock (ADR-321).
/// </summary>
internal sealed partial class SqlStockLedger(InventoryDbContext db) : IStockLedger
{
    // One call's scope: a second take in the same transaction rolls back only its own increments.
    private const string Savepoint = "Reserve";

    // One location's attempt at the unnamed lines; rolling back to it keeps the product locks taken before it.
    private const string AttemptSavepoint = "Allocate";

    // A refused count is undone back to here; the product's lock, taken before it, is kept.
    private const string CountSavepoint = "Count";

    // §7.3's stamp, monotonic per row, so two serialised writers' levels carry strictly ordered OccurredAt values.
    private const string Stamp =
        "CASE WHEN SYSDATETIMEOFFSET() > UpdatedAt THEN SYSDATETIMEOFFSET() ELSE DATEADD(ns, 100, UpdatedAt) END";

    // Held to the commit: a row's absence is held by its key range, so a first count inserts once.
    private const string LockSql =
        """
        SELECT ProductId
        FROM inventory.StockItems WITH (UPDLOCK, HOLDLOCK)
        WHERE ProductId = @ProductId;
        """;

    // DateTimeOffset.MinValue, so the first level's stamp is the statement's instant.
    private const string EnsureSql =
        """
        INSERT INTO inventory.StockItems (ProductId, Available, UpdatedAt)
        SELECT @ProductId, 0, '0001-01-01T00:00:00+00:00'
        WHERE NOT EXISTS (
            SELECT 1 FROM inventory.StockItems WITH (UPDLOCK, HOLDLOCK) WHERE ProductId = @ProductId
        );

        INSERT INTO inventory.LocationStocks (ProductId, LocationId, Committed)
        SELECT @ProductId, @LocationId, 0
        WHERE NOT EXISTS (
            SELECT 1 FROM inventory.LocationStocks WHERE ProductId = @ProductId AND LocationId = @LocationId
        );
        """;

    // Held to the commit: a change of the flag or the source waits for it, and it for that change.
    private const string HoldSql =
        """
        SELECT StockSource
        FROM inventory.Locations WITH (HOLDLOCK)
        WHERE Id = @LocationId;
        """;

    // The write is the lock, so it is the first thing the transaction takes and no row can be added there meanwhile.
    private const string SetEnabledSql =
        """
        UPDATE inventory.Locations
        SET Enabled = @Enabled
        OUTPUT deleted.Enabled
        WHERE Id = @LocationId;
        """;

    private const string HeldProductsSql =
        """
        SELECT s.ProductId
        FROM inventory.LocationStocks s
        WHERE s.LocationId = @LocationId;
        """;

    private const string EnabledLocationsSql =
        """
        SELECT l.Id
        FROM inventory.Locations l
        WHERE l.Enabled = 1
        ORDER BY l.Rank, l.Code;
        """;

    // The check and the increment are one statement, at an enabled location only.
    private static readonly string TakeSql =
        $"""
        UPDATE s
        SET Committed = s.Committed + @Quantity
        FROM inventory.LocationStocks s
            INNER JOIN inventory.Locations l
                ON l.Id = s.LocationId
        WHERE s.ProductId = @ProductId
            AND s.LocationId = @LocationId
            AND l.Enabled = 1
            AND {StockArithmetic.SellableOnHand} - s.Committed >= @Quantity;
        """;

    // No guard: a release returns what was held, whatever the level is now.
    private const string GiveBackSql =
        """
        UPDATE inventory.LocationStocks
        SET Committed = Committed - @Quantity
        WHERE ProductId = @ProductId
            AND LocationId = @LocationId;
        """;

    // An amendment's increase: what is free at the location, at most the quantity asked, and never below nothing.
    private static readonly string TakeUpToSql =
        $"""
        UPDATE s
        SET Committed = s.Committed + t.Taken
        OUTPUT inserted.Committed - deleted.Committed
        FROM inventory.LocationStocks s
            CROSS APPLY (SELECT Free = {StockArithmetic.SellableOnHand} - s.Committed) f
            CROSS APPLY (
                SELECT Taken = CASE
                    WHEN f.Free >= @Quantity THEN @Quantity
                    WHEN f.Free > 0 THEN f.Free
                    ELSE 0
                END
            ) t
        WHERE s.ProductId = @ProductId
            AND s.LocationId = @LocationId;
        """;

    private const string LocalSql =
        """
        SELECT l.Id
        FROM inventory.Locations l
        WHERE l.StockSource = N'Local'
            AND l.Id IN @LocationIds;
        """;

    private const string CloseSql =
        """
        UPDATE rl
        SET Settled = 1
        FROM inventory.ReservationLines rl
            INNER JOIN inventory.Reservations r
                ON r.OrderId = rl.OrderId
        WHERE rl.LocationId = @LocationId
            AND rl.Settled = 0
            AND r.Status = N'Fulfilled';
        """;

    private const string FulfilSql =
        """
        UPDATE inventory.LocationStocks
        SET Committed = Committed - @Quantity
        WHERE ProductId = @ProductId
            AND LocationId = @LocationId
            AND Committed >= @Quantity;
        """;

    // ADR-318: sellable batches first, the earliest expiry first, and no batch is drawn below zero.
    private static readonly string DrawSql =
        $"""
        WITH queue AS (
            SELECT
                b.OnHand,
                Ahead = COALESCE(SUM(b.OnHand) OVER (
                    ORDER BY
                        CASE WHEN {StockArithmetic.Sellable} THEN 0 ELSE 1 END,
                        CASE WHEN b.Expiry IS NULL THEN 1 ELSE 0 END,
                        b.Expiry,
                        b.BatchCode
                    ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING
                ), 0)
            FROM inventory.StockBatches b
            WHERE b.ProductId = @ProductId
                AND b.LocationId = @LocationId
        )
        UPDATE queue
        SET OnHand = OnHand - CASE WHEN @Quantity - Ahead < OnHand THEN @Quantity - Ahead ELSE OnHand END
        WHERE Ahead < @Quantity;
        """;

    // Whether the location, as the count leaves it, sells at least what it has committed.
    private static readonly string FitsSql =
        $"""
        SELECT Value = CAST(CASE WHEN {StockArithmetic.SellableOnHand} >= s.Committed THEN 1 ELSE 0 END AS bit)
        FROM inventory.LocationStocks s
        WHERE s.ProductId = @ProductId
            AND s.LocationId = @LocationId;
        """;

    // A batch with no code is the hand count; its sellable-until is absent, so it counts until it is set again. It
    // replaces coded batches too, which an import left when the location was another system's (ADR-318).
    private const string SetSql =
        """
        DELETE FROM inventory.StockBatches
        WHERE ProductId = @ProductId
            AND LocationId = @LocationId;

        INSERT INTO inventory.StockBatches (ProductId, LocationId, BatchCode, OnHand)
        VALUES (@ProductId, @LocationId, N'', @OnHand);
        """;

    private static readonly string LevelSql =
        $"""
        UPDATE i
        SET Available = {StockArithmetic.Available("@ProductId")}, UpdatedAt = {Stamp}
        OUTPUT inserted.Available, p.LocationAvailable, inserted.UpdatedAt
        FROM inventory.StockItems i
            CROSS APPLY (
                SELECT LocationAvailable = {StockArithmetic.AvailableAt("@ProductId", "@LocationId")}
            ) p
        WHERE i.ProductId = @ProductId;
        """;

    // LevelSql over a set, so many products cost one round trip rather than one each. The caller holds every row, and
    // FORCESEEK keeps the write to them.
    private static readonly string LevelsSql =
        $"""
        UPDATE i
        SET Available = {StockArithmetic.Available("i.ProductId")}, UpdatedAt = {Stamp}
        OUTPUT inserted.ProductId, inserted.Available, p.LocationAvailable, inserted.UpdatedAt
        FROM inventory.StockItems i WITH (FORCESEEK)
            INNER JOIN OPENJSON(@Products) WITH (ProductId uniqueidentifier '$') k
                ON k.ProductId = i.ProductId
            CROSS APPLY (
                SELECT LocationAvailable = {StockArithmetic.AvailableAt("i.ProductId", "@LocationId")}
            ) p;
        """;

    // The sweep's application lock, held to the commit: a second replica's sweep gives up at once rather than queue.
    private const string SweepLockSql =
        """
        DECLARE @taken int;
        EXEC @taken = sp_getapplock
            @Resource = 'inventory.expiry-sweep', @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 0;
        SELECT Taken = CONVERT(bit, CASE WHEN @taken >= 0 THEN 1 ELSE 0 END);
        """;

    // Where the last sweep stopped, the beginning on the first, and the database's now, which sellable-until meets.
    private const string SweepWindowSql =
        """
        INSERT INTO inventory.ExpirySweeps (Id, SweptThrough)
        SELECT 1, '0001-01-01T00:00:00+00:00'
        WHERE NOT EXISTS (SELECT 1 FROM inventory.ExpirySweeps WHERE Id = 1);

        SELECT SweptThrough, SweptTo = SYSDATETIMEOFFSET()
        FROM inventory.ExpirySweeps
        WHERE Id = 1;
        """;

    // Read locked, as a snapshot reads a location an enable in flight has counted as disabled and the mark would pass a
    // batch nobody wrote; an enable after this writes that batch's level itself. On its own, so no batch is held while
    // it waits for a location, the order an import would close a cycle with (ADR-332).
    private const string SweptLocationsSql =
        """
        SELECT l.Id
        FROM inventory.Locations l WITH (READCOMMITTEDLOCK)
        WHERE l.Enabled = 1;
        """;

    // With ties, so every batch at the last instant taken is in this sweep and the next may start strictly after it.
    // Read locked too, as a snapshot misses a batch a writer has not committed.
    private const string PassedSql =
        """
        SELECT TOP (@Limit) WITH TIES b.ProductId, b.LocationId, b.SellableUntil
        FROM inventory.StockBatches b WITH (READCOMMITTEDLOCK)
        WHERE b.LocationId IN @LocationIds
            AND b.SellableUntil > @SweptThrough
            AND b.SellableUntil <= @SweptTo
        ORDER BY b.SellableUntil;
        """;

    private const string SweptSql =
        """
        UPDATE inventory.ExpirySweeps
        SET SweptThrough = @SweptThrough
        WHERE Id = 1;
        """;

    private sealed record LevelRow
    {
        public Guid ProductId { get; init; }
        public decimal Available { get; init; }
        public decimal LocationAvailable { get; init; }
        public DateTimeOffset UpdatedAt { get; init; }
    }

    private sealed record SweepWindow
    {
        public DateTimeOffset SweptThrough { get; init; }
        public DateTimeOffset SweptTo { get; init; }
    }

    private sealed record PassedBatch
    {
        public Guid ProductId { get; init; }
        public Guid LocationId { get; init; }
        public DateTimeOffset SellableUntil { get; init; }
    }

    public async Task<LedgerOutcome> TryTakeAsync(IReadOnlyList<ReservationLine> lines, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();
        ReservationLine[] ordered = [.. lines.OrderBy(l => l.ProductId.Value)];

        foreach (ReservationLine line in ordered)
            await ExecuteAsync(connection, transaction, LockSql, new { ProductId = line.ProductId.Value }, ct);

        await ExecuteAsync(connection, transaction, $"SAVE TRANSACTION {Savepoint};", null, ct);

        // A line naming a location is reserved there or not at all; nothing looks elsewhere for it.
        List<ProductId> unavailable = [];
        foreach (ReservationLine line in ordered.Where(l => l.LocationId is not null))
        {
            if (!await TakeAsync(connection, transaction, line.LocationId!.Value, line, ct))
                unavailable.Add(line.ProductId);
        }

        ReservationLine[] unnamed = [.. ordered.Where(l => l.LocationId is null)];
        LocationId? allocated = null;
        if (unnamed.Length > 0)
        {
            (allocated, IReadOnlyList<ProductId> shortUnnamed) =
                await AllocateAsync(connection, transaction, unnamed, ct);
            unavailable.AddRange(shortUnnamed);
        }

        if (unavailable.Count > 0)
        {
            await ExecuteAsync(connection, transaction, $"ROLLBACK TRANSACTION {Savepoint};", null, ct);
            return new LedgerOutcome([], [], unavailable);
        }

        ReservationLine[] held = [.. lines.Select(l => l.LocationId is null ? l with { LocationId = allocated } : l)];
        List<ReservedLevel> levels = [];
        foreach (ReservationLine line in held.OrderBy(l => l.ProductId.Value))
            levels.Add(await LevelAsync(connection, transaction, line.ProductId, Place(line), ct));

        return new LedgerOutcome(held, levels, []);
    }

    public async Task<IReadOnlyList<ReservedLevel>> GiveBackAsync(
        IReadOnlyList<ReservationLine> lines,
        CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();
        ReservationLine[] ordered = [.. lines.OrderBy(l => l.ProductId.Value)];

        foreach (ReservationLine line in ordered)
            await ExecuteAsync(connection, transaction, LockSql, new { ProductId = line.ProductId.Value }, ct);

        List<ReservedLevel> levels = [];
        foreach (ReservationLine line in ordered)
        {
            await GiveBackAsync(connection, transaction, line, ct);
            levels.Add(await LevelAsync(connection, transaction, line.ProductId, Place(line), ct));
        }

        return levels;
    }

    public async Task<MoveOutcome> MoveAsync(
        IReadOnlyList<ReservationLine> held,
        IReadOnlyList<ReservationLine> wanted,
        CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();
        Dictionary<ProductId, ReservationLine> before = held.ToDictionary(l => l.ProductId);

        // A settled line takes its new quantity and moves nothing: its location's figures have its sale (ADR-332).
        (ReservationLine Line, decimal Delta, ReservationLine? Leaves)[] moves =
        [
            .. wanted
                .Select(l =>
                {
                    ReservationLine? from = before.GetValueOrDefault(l.ProductId);
                    bool leaves = from is { Quantity: > 0 } && from.LocationId != l.LocationId;
                    return (Line: l, Delta: l.Quantity - (from?.Quantity ?? 0), Leaves: leaves ? from : null);
                })
                .Where(m => (m.Delta != 0 || m.Leaves is not null) && !m.Line.Settled)
                .OrderBy(m => m.Line.ProductId.Value)
        ];

        // An increase may add the product's row at its location, so that location is held before any product, and in id
        // order, so two amendments holding two locations queue rather than wait on each other (ADR-321).
        foreach (LocationId location in moves
                     .Where(m => m.Delta > 0 || m.Leaves is not null)
                     .SelectMany(m => m.Leaves is { } from ? [Place(m.Line), Place(from)] : new[] { Place(m.Line) })
                     .Distinct()
                     .OrderBy(l => l.Value))
            await HoldLocationAsync(connection, transaction, location, ct);

        foreach ((ReservationLine line, _, _) in moves)
            await ExecuteAsync(connection, transaction, LockSql, new { ProductId = line.ProductId.Value }, ct);

        Dictionary<ProductId, ReservationLine> after = wanted.ToDictionary(l => l.ProductId);
        List<ReservationLine> shortfalls = [];
        List<ReservedLevel> levels = [];
        foreach ((ReservationLine asked, decimal delta, ReservationLine? leaves) in moves)
        {
            ReservationLine line = asked;
            if (leaves is not null)
            {
                if (await TakeAsync(connection, transaction, Place(asked), asked, ct))
                {
                    await GiveBackAsync(connection, transaction, leaves, ct);
                    levels.Add(await LevelAsync(connection, transaction, line.ProductId, Place(leaves), ct));
                    levels.Add(await LevelAsync(connection, transaction, line.ProductId, Place(asked), ct));
                    continue;
                }

                after[line.ProductId] = line = leaves with { Quantity = asked.Quantity };
                if (delta == 0)
                    continue;
            }

            ReservationLine step = line with { Quantity = Math.Abs(delta) };
            if (delta < 0)
            {
                await GiveBackAsync(connection, transaction, step, ct);
            }
            else
            {
                // A product new to the order may have no row at the location yet.
                await ExecuteAsync(connection, transaction, EnsureSql, Parameters(step), ct);
                decimal taken = await connection.QuerySingleAsync<decimal>(
                    new CommandDefinition(TakeUpToSql, Parameters(step), transaction, cancellationToken: ct));

                if (taken < delta)
                {
                    after[line.ProductId] = line with { Quantity = line.Quantity - delta + taken };
                    shortfalls.Add(line with { Quantity = delta - taken });
                }
            }

            levels.Add(await LevelAsync(connection, transaction, line.ProductId, Place(line), ct));
        }

        return new MoveOutcome([.. wanted.Select(l => after[l.ProductId])], shortfalls, levels);
    }

    public async Task<IReadOnlyList<ReservationLine>> FulfilAsync(
        IReadOnlyList<ReservationLine> lines,
        CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        // Read with no hold: a source cannot change while a held reservation has an open line there (ADR-321).
        IEnumerable<Guid> local = await connection.QueryAsync<Guid>(
            new CommandDefinition(
                LocalSql,
                new { LocationIds = lines.Select(l => Place(l).Value).Distinct() },
                transaction,
                cancellationToken: ct));
        ReservationLine[] ordered =
        [
            .. lines.Where(l => local.Contains(Place(l).Value)).OrderBy(l => l.ProductId.Value)
        ];

        foreach (ReservationLine line in ordered)
            await ExecuteAsync(connection, transaction, LockSql, new { ProductId = line.ProductId.Value }, ct);

        foreach (ReservationLine line in ordered)
        {
            int affected = await ExecuteAsync(connection, transaction, FulfilSql, Parameters(line), ct);

            // Committed below what this line holds is the ledger disagreeing with itself; retrying will not fix it
            // and acking would hide it.
            if (affected == 0)
            {
                throw new InvalidOperationException(
                    $"Product {line.ProductId} has less committed at {line.LocationId} than this reservation holds.");
            }

            // The draw leaves the sum as it was, and a fulfilment publishes no level, so the row stays the level last
            // published; a batch that has stopped being sellable since is the sweep's to write (ADR-328).
            await ExecuteAsync(connection, transaction, DrawSql, Parameters(line), ct);
        }

        return ordered;
    }

    public async Task CloseAsync(LocationId location, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        await ExecuteAsync(connection, transaction, CloseSql, new { LocationId = location.Value }, ct);
    }

    public async Task<ReservedLevel?> SetOnHandAsync(
        LocationId location,
        ProductId product,
        decimal onHand,
        CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();
        var parameters = new { ProductId = product.Value, LocationId = location.Value, OnHand = onHand };

        await HoldLocationAsync(connection, transaction, location, ct);
        await ExecuteAsync(connection, transaction, EnsureSql, parameters, ct);
        await ExecuteAsync(connection, transaction, $"SAVE TRANSACTION {CountSavepoint};", null, ct);
        await ExecuteAsync(connection, transaction, SetSql, parameters, ct);

        // A stock-take cannot make a location hold less than it has promised.
        bool fits = await connection.QuerySingleAsync<bool>(
            new CommandDefinition(FitsSql, parameters, transaction: transaction, cancellationToken: ct));
        if (fits)
            return await LevelAsync(connection, transaction, product, location, ct);

        await ExecuteAsync(connection, transaction, $"ROLLBACK TRANSACTION {CountSavepoint};", null, ct);
        return null;
    }

    public async Task<StockSource?> HoldAsync(LocationId location, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        return await HoldLocationAsync(connection, transaction, location, ct);
    }

    public async Task<bool?> SetEnabledAsync(LocationId location, bool enabled, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        return await connection.QuerySingleOrDefaultAsync<bool?>(
            new CommandDefinition(
                SetEnabledSql,
                new { LocationId = location.Value, Enabled = enabled },
                transaction,
                cancellationToken: ct));
    }

    public async Task<IReadOnlyList<ReservedLevel>> RelevelAsync(LocationId location, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        // Every row there was added under the location's hold, which SetEnabledAsync's write now keeps out. Ordered
        // here, since SQL Server orders a uniqueidentifier otherwise than the ledger's other statements do.
        Guid[] products =
        [
            .. (await connection.QueryAsync<Guid>(
                new CommandDefinition(
                    HeldProductsSql,
                    new { LocationId = location.Value },
                    transaction,
                    cancellationToken: ct)))
                .Order()
        ];

        await ExecuteAsync(
            connection,
            transaction,
            LockProductsSql,
            new { Keys = JsonSerializer.Serialize(products) },
            ct);

        return await LevelsAsync(connection, transaction, products, location, ct);
    }

    public async Task<SweepOutcome?> SweepExpiredAsync(int limit, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        if (!await connection.QuerySingleAsync<bool>(
                new CommandDefinition(SweepLockSql, transaction: transaction, cancellationToken: ct)))
            return null;

        SweepWindow window = await connection.QuerySingleAsync<SweepWindow>(
            new CommandDefinition(SweepWindowSql, transaction: transaction, cancellationToken: ct));

        IEnumerable<Guid> enabled = await connection.QueryAsync<Guid>(
            new CommandDefinition(SweptLocationsSql, transaction: transaction, cancellationToken: ct));

        PassedBatch[] passed =
        [
            .. await connection.QueryAsync<PassedBatch>(
                new CommandDefinition(
                    PassedSql,
                    new { Limit = limit, LocationIds = enabled, window.SweptThrough, window.SweptTo },
                    transaction,
                    cancellationToken: ct))
        ];

        // At the bound the next sweep starts after the last instant taken, which the ties brought in whole.
        bool filled = passed.Length >= limit;
        DateTimeOffset through = filled ? passed.Max(b => b.SellableUntil) : window.SweptTo;
        await ExecuteAsync(connection, transaction, SweptSql, new { SweptThrough = through }, ct);

        // Ordered here, as RelevelAsync orders its products, so the locks are taken in the ledger's one order.
        (ProductId Product, LocationId Location)[] moved =
        [
            .. passed
                .Select(b => (b.ProductId, b.LocationId))
                .Distinct()
                .OrderBy(b => b.ProductId)
                .Select(b => (new ProductId(b.ProductId), new LocationId(b.LocationId)))
        ];

        foreach (ProductId product in moved.Select(m => m.Product).Distinct())
            await ExecuteAsync(connection, transaction, LockSql, new { ProductId = product.Value }, ct);

        List<ReservedLevel> levels = [];
        foreach ((ProductId product, LocationId location) in moved)
            levels.Add(await LevelAsync(connection, transaction, product, location, ct));

        return new SweepOutcome(levels, filled);
    }

    private static async Task<StockSource?> HoldLocationAsync(
        DbConnection connection,
        DbTransaction transaction,
        LocationId location,
        CancellationToken ct)
    {
        string? source = await connection.QuerySingleOrDefaultAsync<string>(
            new CommandDefinition(HoldSql, new { LocationId = location.Value }, transaction, cancellationToken: ct));

        return source is null ? null : Enum.Parse<StockSource>(source);
    }

    // The enabled locations by rank, the first that has every line in full taking them all: never a split.
    private static async Task<(LocationId?, IReadOnlyList<ProductId>)> AllocateAsync(
        DbConnection connection,
        DbTransaction transaction,
        IReadOnlyList<ReservationLine> unnamed,
        CancellationToken ct)
    {
        IEnumerable<Guid> candidates = await connection.QueryAsync<Guid>(
            new CommandDefinition(EnabledLocationsSql, transaction: transaction, cancellationToken: ct));

        // The first location's unavailable products are the answer when none fits: with one location, today's answer.
        List<ProductId>? firstShort = null;

        foreach (LocationId location in candidates.Select(id => new LocationId(id)))
        {
            await ExecuteAsync(connection, transaction, $"SAVE TRANSACTION {AttemptSavepoint};", null, ct);
            List<ProductId> shortHere = [];

            foreach (ReservationLine line in unnamed)
            {
                if (await TakeAsync(connection, transaction, location, line, ct))
                    continue;

                shortHere.Add(line.ProductId);
                if (firstShort is not null)
                    break;
            }

            if (shortHere.Count == 0)
                return (location, []);

            await ExecuteAsync(connection, transaction, $"ROLLBACK TRANSACTION {AttemptSavepoint};", null, ct);
            firstShort ??= shortHere;
        }

        return (null, firstShort ?? [.. unnamed.Select(l => l.ProductId)]);
    }

    private static async Task GiveBackAsync(
        DbConnection connection,
        DbTransaction transaction,
        ReservationLine line,
        CancellationToken ct)
    {
        // A held line implies its row; a release that skipped it would publish StockReleased for stock it never
        // returned, so the transaction rolls back instead.
        if (await ExecuteAsync(connection, transaction, GiveBackSql, Parameters(line), ct) == 0)
        {
            throw new InvalidOperationException(
                $"Product {line.ProductId} has a held line and no stock row at {line.LocationId}.");
        }
    }

    private static async Task<bool> TakeAsync(
        DbConnection connection,
        DbTransaction transaction,
        LocationId location,
        ReservationLine line,
        CancellationToken ct) =>
        await ExecuteAsync(
            connection,
            transaction,
            TakeSql,
            new { ProductId = line.ProductId.Value, LocationId = location.Value, line.Quantity },
            ct) == 1;

    private static async Task<ReservedLevel> LevelAsync(
        DbConnection connection,
        DbTransaction transaction,
        ProductId product,
        LocationId location,
        CancellationToken ct)
    {
        LevelRow row = await connection.QuerySingleOrDefaultAsync<LevelRow>(
                new CommandDefinition(
                    LevelSql,
                    new { ProductId = product.Value, LocationId = location.Value },
                    transaction: transaction,
                    cancellationToken: ct)) ??
            throw new InvalidOperationException($"Product {product} moved with no StockItems row.");

        return new ReservedLevel(product, row.Available, location, row.LocationAvailable, row.UpdatedAt);
    }

    // In the order given, since OUTPUT promises none.
    private static async Task<IReadOnlyList<ReservedLevel>> LevelsAsync(
        DbConnection connection,
        DbTransaction transaction,
        IReadOnlyList<Guid> products,
        LocationId location,
        CancellationToken ct)
    {
        Dictionary<Guid, LevelRow> rows = (await connection.QueryAsync<LevelRow>(
                new CommandDefinition(
                    LevelsSql,
                    new { Products = JsonSerializer.Serialize(products), LocationId = location.Value },
                    transaction,
                    cancellationToken: ct)))
            .ToDictionary(r => r.ProductId);

        return
        [
            .. products.Select(id => rows.TryGetValue(id, out LevelRow? row)
                ? new ReservedLevel(
                    new ProductId(id),
                    row.Available,
                    location,
                    row.LocationAvailable,
                    row.UpdatedAt)
                : throw new InvalidOperationException($"Product {id} moved with no StockItems row."))
        ];
    }

    private static object Parameters(ReservationLine line) =>
        new { ProductId = line.ProductId.Value, LocationId = Place(line).Value, line.Quantity };

    private static LocationId Place(ReservationLine line) =>
        line.LocationId ??
        throw new InvalidOperationException($"Product {line.ProductId} has a held line with no location.");

    private static Task<int> ExecuteAsync(
        DbConnection connection,
        DbTransaction transaction,
        string sql,
        object? parameters,
        CancellationToken ct) =>
        connection.ExecuteAsync(new CommandDefinition(sql, parameters, transaction, cancellationToken: ct));

    private (DbConnection, DbTransaction) Current()
    {
        IDbContextTransaction? current = db.Database.CurrentTransaction;

        // EfUnitOfWork.ExecuteRawAsync's refusal: with no transaction the statement autocommits outside the unit.
        if (current is null)
        {
            throw new InvalidOperationException(
                "The stock ledger runs only inside the unit of work's transaction (§6.3).");
        }

        return (db.Database.GetDbConnection(), current.GetDbTransaction());
    }
}
