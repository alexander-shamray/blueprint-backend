using System.Data;
using Common.Application;
using Common.Contracts.Catalog.V1;
using Common.Domain;
using Dapper;
using Ordering.Domain.Common;

namespace Ordering.Infrastructure.Projections;

/// <summary>§6.6's price projection, the read model <c>PlaceOrder</c>'s write path depends on.</summary>
/// <remarks>
/// Public, because §6.2's scan is public-only and an internal handler registers as nothing with the endpoint
/// still bound. It has no rebuild path of its own: Catalog's republish is the one (§6.6, ADR-090).
/// </remarks>
public sealed class ProductPriceProjection(
    IDbConnectionFactory connections,
    PriceCopyMetrics metrics,
    TimeProvider clock)
    : IIntegrationEventHandler<ProductPublished>,
      IIntegrationEventHandler<PriceChanged>,
      IIntegrationEventHandler<ProductDiscontinued>,
      IIntegrationEventHandler<ProductSuspended>,
      IIntegrationEventHandler<ProductResumed>
{
    /// <summary>§6.6's upsert, which answers whether a row it already held changed its amount; each
    /// <c>WITH (HOLDLOCK)</c> guards a different absence (§6.6).</summary>
    private const string UpsertSql =
        """
        SET XACT_ABORT ON;

        DECLARE @Written TABLE (Previous decimal(19, 4) NULL, Amount decimal(19, 4) NOT NULL);

        BEGIN TRANSACTION;

        -- The watermark is read FIRST, and under HOLDLOCK, and both halves are
        -- load-bearing. A withdrawal newer than this event means Catalog has
        -- since pulled the product, so the row this statement is about to
        -- write is not orderable — whether or not a row for this currency
        -- existed when the withdrawal ran.
        --
        -- HOLDLOCK because the interesting answer is an ABSENCE: at read
        -- committed the lock is released immediately, so a discontinuation can
        -- commit between this read and the insert below and leave a withdrawn
        -- product available. A key-range lock on this ProductId is what makes
        -- "no withdrawal" hold until COMMIT. HOLDLOCK on ProductPrices does
        -- not reach this table.
        --
        -- FIRST because the discontinue statement takes these two tables in
        -- this order as well. Same order, no cycle — the deadlock that
        -- otherwise appears the moment both statements run concurrently for
        -- one product.
        DECLARE @IsAvailable bit =
            CASE
                WHEN EXISTS (
                    SELECT 1
                    FROM ordering.ProductWithdrawals WITH (HOLDLOCK)
                    WHERE ProductId = @ProductId
                        AND WithdrawnAt >= @OccurredAt)
                THEN 0
                ELSE 1
            END;

        MERGE ordering.ProductPrices WITH (HOLDLOCK) AS target
        USING (SELECT ProductId = @ProductId, Currency = @Currency) AS source
            ON target.ProductId = source.ProductId
            AND target.Currency = source.Currency
        -- NOT MATCHED is the branch no UpdatedAt comparison can cover, because
        -- there is no target row to compare against — which is why the
        -- withdrawal watermark exists at all.
        WHEN NOT MATCHED THEN
            INSERT (ProductId, Currency, Amount, IsAvailable, UpdatedAt)
            VALUES (@ProductId, @Currency, @Amount, @IsAvailable, @OccurredAt)
        -- The out-of-order guard. At-least-once delivery (§9.4) means a
        -- redelivered ProductPublished can arrive after the PriceChanged that
        -- superseded it, and without this line the older amount wins and stays
        -- won — a wrong price on the write path, with nothing failing.
        --
        -- STRICT here, where the withdrawal comparison is not, and §6.6 argues
        -- the asymmetry: a tie between a price and a withdrawal has a business
        -- answer (only a later price re-lists), and a tie between two prices
        -- has none. Catalog does not send one: it stamps a product's events
        -- in the order they committed, so a tie that reaches this line is a
        -- redelivery, outside the window ADR-075 names.
        WHEN MATCHED AND target.UpdatedAt < @OccurredAt THEN
            UPDATE SET Amount = @Amount, IsAvailable = @IsAvailable, UpdatedAt = @OccurredAt
        OUTPUT deleted.Amount, inserted.Amount INTO @Written (Previous, Amount);

        COMMIT;

        -- After COMMIT, so the answer is about a write that landed. An insert
        -- has no previous amount, and NULL differs from nothing. Both sides are
        -- the column's, so a parameter's own scale is not read as a change.
        SELECT AmountChanged = CAST(
            CASE
                WHEN EXISTS (SELECT 1 FROM @Written WHERE Previous <> Amount)
                THEN 1
                ELSE 0
            END AS bit);
        """;

    /// <summary>§6.6's discontinue: a product-level watermark and the existing rows, in one transaction.</summary>
    /// <remarks>
    /// Flags rather than deletes, so a past order keeps its price; <see cref="Persistence.ProductWithdrawal"/>
    /// covers the rows that do not exist yet (§6.6).
    /// </remarks>
    private const string DiscontinueSql =
        """
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;

        -- The watermark first, because it is the half that must survive having
        -- no price row to write to. Monotonic: a redelivered or stale
        -- withdrawal must not move it backwards over a later one.
        MERGE ordering.ProductWithdrawals WITH (HOLDLOCK) AS target
        USING (SELECT ProductId = @ProductId) AS source
            ON target.ProductId = source.ProductId
        WHEN NOT MATCHED THEN
            INSERT (ProductId, WithdrawnAt)
            VALUES (@ProductId, @OccurredAt)
        WHEN MATCHED AND target.WithdrawnAt < @OccurredAt THEN
            UPDATE SET WithdrawnAt = @OccurredAt;

        -- Then the rows that already exist. The watermark covers the ones that
        -- do not, so between them every currency is reached.
        UPDATE ordering.ProductPrices
        SET IsAvailable = 0, UpdatedAt = @OccurredAt
        WHERE ProductId = @ProductId
            AND UpdatedAt <= @OccurredAt;

        COMMIT;
        """;

    /// <summary>The product's unit, step and tolerance, written once, as publication fixes them (ADR-311), and its
    /// tax category, written once it is known (ADR-337).</summary>
    private const string UnitSql =
        """
        -- Every copy of the event carries the same unit, step and tolerance,
        -- so a later one changes nothing but a category the row has none of:
        -- an earlier copy may have been published without it.
        MERGE ordering.ProductUnits WITH (HOLDLOCK) AS target
        USING (SELECT ProductId = @ProductId) AS source
            ON target.ProductId = source.ProductId
        WHEN NOT MATCHED THEN
            INSERT (ProductId, Unit, QuantityStep, QuantityTolerance, TaxCategory)
            VALUES (@ProductId, @Unit, @QuantityStep, @QuantityTolerance, @TaxCategory)
        WHEN MATCHED AND target.TaxCategory IS NULL AND @TaxCategory IS NOT NULL THEN
            UPDATE SET TaxCategory = @TaxCategory;
        """;

    /// <summary>§6.6's suspended mark: the newest of the two events wins, and no price moves it (ADR-291).</summary>
    private const string SuspendSql =
        """
        -- Strict, as the price upsert's guard is: Catalog stamps a product's
        -- events in commit order (ADR-075), so a tie is a redelivery.
        MERGE ordering.ProductSuspensions WITH (HOLDLOCK) AS target
        USING (SELECT ProductId = @ProductId) AS source
            ON target.ProductId = source.ProductId
        WHEN NOT MATCHED THEN
            INSERT (ProductId, IsSuspended, ChangedAt)
            VALUES (@ProductId, @IsSuspended, @OccurredAt)
        WHEN MATCHED AND target.ChangedAt < @OccurredAt THEN
            UPDATE SET IsSuspended = @IsSuspended, ChangedAt = @OccurredAt;
        """;

    public async Task HandleAsync(ProductPublished integrationEvent, CancellationToken ct)
    {
        // Absent members are an older publisher and ADR-268's defaults: a piece, a step of one, no tolerance.
        string unit = integrationEvent.Unit ?? UnitsOfMeasure.Piece;
        decimal step = integrationEvent.QuantityStep ?? 1m;
        decimal tolerance = integrationEvent.QuantityTolerance ?? 0m;

        // Refused rather than stored: PlaceOrder divides by the step and judges a quantity in the unit, so a bad
        // one would fail every order for the product. A unit this host does not list was released out of order
        // (ADR-268), and the error queue is where that shows.
        if (UnitsOfMeasure.DecimalPlacesOf(unit) is not { } places
            || step <= 0
            || decimal.Round(step, places) != step
            || tolerance is < 0 or > 1)
        {
            throw new InvalidOperationException(
                $"{nameof(ProductPublished)} for product {integrationEvent.ProductId} carries a unit, step or " +
                "tolerance ADR-268 does not admit.");
        }

        // Before the price, so a product is never orderable here on the defaults while its own row is owed.
        await ExecuteAsync(
            UnitSql,
            new
            {
                integrationEvent.ProductId,
                Unit = unit,
                QuantityStep = step,
                QuantityTolerance = tolerance,
                TaxCategory = TaxCategoryOf(integrationEvent)
            },
            ct);

        await UpsertAsync(
            integrationEvent.ProductId,
            integrationEvent.Currency,
            integrationEvent.Amount,
            integrationEvent.OccurredAt,
            ct);
    }

    /// <summary>One no table could name is none: the default category prices it, where refusing the event would
    /// make the product unorderable (ADR-337).</summary>
    private static string? TaxCategoryOf(ProductPublished integrationEvent) =>
        integrationEvent.TaxCategory is { } category && TaxRate.IsCategory(category) ? category : null;

    public async Task HandleAsync(PriceChanged integrationEvent, CancellationToken ct)
    {
        bool changed = await UpsertAsync(
            integrationEvent.ProductId,
            integrationEvent.Currency,
            integrationEvent.Amount,
            integrationEvent.OccurredAt,
            ct);

        // Only here, and only for an amount that moved: a republish of a healthy row is days old (ADR-415).
        if (changed)
            metrics.Changed(clock.GetUtcNow() - integrationEvent.OccurredAt);
    }

    public Task HandleAsync(ProductDiscontinued integrationEvent, CancellationToken ct) =>
        ExecuteAsync(
            DiscontinueSql,
            new { integrationEvent.ProductId, integrationEvent.OccurredAt },
            ct);

    public Task HandleAsync(ProductSuspended integrationEvent, CancellationToken ct) =>
        ExecuteAsync(
            SuspendSql,
            new { integrationEvent.ProductId, IsSuspended = true, integrationEvent.OccurredAt },
            ct);

    public Task HandleAsync(ProductResumed integrationEvent, CancellationToken ct) =>
        ExecuteAsync(
            SuspendSql,
            new { integrationEvent.ProductId, IsSuspended = false, integrationEvent.OccurredAt },
            ct);

    /// <summary>One statement for both price-bearing events, so neither can end up without the guard (§6.6).</summary>
    /// <remarks>Upper-cased on both sides, since nothing upstream normalises it (§6.4, §6.6).</remarks>
    /// <returns>Whether the amount of a row already there changed.</returns>
    private async Task<bool> UpsertAsync(
        Guid productId,
        string currency,
        decimal amount,
        DateTimeOffset occurredAt,
        CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        return await connection.ExecuteScalarAsync<bool>(
            new CommandDefinition(
                UpsertSql,
                new
                {
                    ProductId = productId,
                    // Not Unicode, as the column is not: an nvarchar turns the MERGE's seek for one key into a scan of
                    // the product's rows, which locks the next key too, and deliveries of one new price that take
                    // the two in opposite orders deadlock. No length, since one would cut a longer code to three.
                    Currency = new DbString { Value = currency.ToUpperInvariant(), IsAnsi = true },
                    Amount = amount,
                    OccurredAt = occurredAt
                },
                cancellationToken: ct));
    }

    /// <summary>Its own connection, never the write transaction (§6.6, §7.5).</summary>
    private async Task ExecuteAsync(string sql, object parameters, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        await connection.ExecuteAsync(new CommandDefinition(sql, parameters, cancellationToken: ct));
    }
}
