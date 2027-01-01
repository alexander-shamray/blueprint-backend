// Removed with: Ordering
using System.Data;
using System.Text.Json;
using Common.Application;
using Dapper;

namespace Web.Bff.Orders;

/// <summary>E.6.10's two reads over ADR-051's projection, bound to a customer the caller never names.</summary>
public sealed class OrderReader(IDbConnectionFactory connections)
{
    /// <summary>The columns both reads select, so the two routes cannot read different facts about one row.</summary>
    private const string Columns =
        """
        o.OrderId, o.Currency, o.TotalAmount, o.PlacedAt, o.ConfirmedAt, o.DispatchedAt, o.DeliveredAt,
        o.CancelledAt, o.CancelOutcome, o.AuthorisedAt, o.AuthorisedAmount, o.RefundedAt, o.RefundedAmount,
        o.PaymentCurrency, o.TrackingNumber, o.FirstSeenAt, o.AsOf
        """;

    /// <summary>What both pages select, narrowed to the buyer's rows of <c>IX_Orders_Owned</c>.</summary>
    private const string Owned =
        $"""
        SELECT TOP (@Take) {Columns}
        FROM bff.Orders o
        -- IS NOT NULL repeats the index's filter, so the seek matches it whatever the parameter.
        WHERE o.CustomerId = @CustomerId
            AND o.CustomerId IS NOT NULL
        """;

    /// <summary>The index's own order, so the walk needs no sort; the id breaks a tie across a page.</summary>
    private const string Newest =
        """

        ORDER BY o.FirstSeenAt DESC, o.OrderId DESC;
        """;

    // A cursor's page has a statement of its own, so the seek reaches the cursor rather than the buyer's newest row;
    // an "@After IS NULL OR" predicate cannot seek, as ADR-179 found for Catalog's.
    internal const string FirstPageSql = Owned + Newest;

    internal const string AfterPageSql =
        Owned +
        """

            AND (o.FirstSeenAt < @AfterFirstSeenAt
                OR (o.FirstSeenAt = @AfterFirstSeenAt AND o.OrderId < @AfterId))
        """ +
        Newest;

    /// <summary>The caller's locale's name, else its language's; none reads the product's own (ADR-305).</summary>
    private const string LocalisedName =
        """
        SELECT TOP (1) pn.Name
        FROM bff.ProductNames pn
        WHERE pn.ProductId = l.ProductId
            AND pn.Locale IN (@Locale, @Language)
        ORDER BY LEN(pn.Locale) DESC
        """;

    /// <summary>Every line and name on the page in one statement, the ids as one JSON parameter (§6.6).</summary>
    private const string PageLinesSql =
        $"""
        SELECT l.OrderId, l.LineNumber, l.ProductId, l.Quantity, l.UnitPrice, ProductName = COALESCE(n.Name, p.Name)
        FROM bff.OrderLines l
        INNER JOIN OPENJSON(@OrderIds) j
            ON l.OrderId = CAST(j.value AS uniqueidentifier)
        LEFT JOIN bff.Products p
            ON p.ProductId = l.ProductId
        OUTER APPLY ({LocalisedName}) n;
        """;

    /// <summary>The row, its lines and its pending proposals, each filtered on id and customer, so another's order
    /// reads as none.</summary>
    /// <remarks>What <c>Columns</c> leaves out is the detail's alone, so <c>IX_Orders_Owned</c> needs none of it
    /// (ADR-248, ADR-329).</remarks>
    private const string DetailSql =
        $"""
        SELECT {Columns}, o.PaymentActionKind, o.PaymentActionExpiresAt, o.AuthorisationAmount, o.PackedAt, o.Revision,
            o.Breakdown, o.Repricing, o.PriceHeldUntil, o.ReceiptIssuedAt
        FROM bff.Orders o
        WHERE o.OrderId = @OrderId
            AND o.CustomerId = @CustomerId;

        SELECT l.OrderId, l.LineNumber, l.LineId, l.ProductId, l.Unit, l.OrderedQuantity, l.Quantity, l.UnitPrice,
            l.DiscountAmount, l.TaxAmount, l.TaxRate, ProductName = COALESCE(n.Name, p.Name)
        FROM bff.OrderLines l
        INNER JOIN bff.Orders o
            ON o.OrderId = l.OrderId
            AND o.CustomerId = @CustomerId
        LEFT JOIN bff.Products p
            ON p.ProductId = l.ProductId
        OUTER APPLY ({LocalisedName}) n
        WHERE l.OrderId = @OrderId;

        -- Ordering holds one pending at a time (ADR-335); TOP answers the moment a second arrived before the first's
        -- end. One that was paid for has none of its own: the amendment applied on its supplement is it (ADR-379).
        WITH Latest AS (
            SELECT TOP (1) op.ProposalId, op.Currency, op.TotalAmount, op.Lines, op.ProposedAt, op.ExpiresAt,
                op.SupplementAmount, op.SupplementSequence, op.PaymentExpiresAt
            FROM bff.OrderProposals op
            INNER JOIN bff.Orders o
                ON o.OrderId = op.OrderId
                AND o.CustomerId = @CustomerId
            WHERE op.OrderId = @OrderId
                AND op.ProposedAt IS NOT NULL
                AND op.ClosedAt IS NULL
                AND (op.SupplementSequence IS NULL OR op.SupplementSequence > COALESCE(o.AppliedSupplement, 0))
            ORDER BY op.ProposedAt DESC, op.ProposalId
        )
        SELECT latest.ProposalId, latest.Currency, latest.TotalAmount, latest.ProposedAt, latest.ExpiresAt,
            latest.SupplementAmount, latest.SupplementSequence, latest.PaymentExpiresAt,
            l.LineNumber, l.ProductId, l.Unit, l.CurrentQuantity, l.Quantity, l.UnitPrice, l.ReplacesProductId,
            ProductName = COALESCE(n.Name, p.Name)
        FROM Latest latest
        CROSS APPLY OPENJSON(latest.Lines)
            WITH (
                LineNumber int '$.LineNumber',
                ProductId uniqueidentifier '$.ProductId',
                Unit nvarchar(3) '$.Unit',
                CurrentQuantity decimal(19, 3) '$.CurrentQuantity',
                Quantity decimal(19, 3) '$.Quantity',
                UnitPrice decimal(19, 4) '$.UnitPrice',
                ReplacesProductId uniqueidentifier '$.ReplacesProductId') AS l
        LEFT JOIN bff.Products p
            ON p.ProductId = l.ProductId
        OUTER APPLY ({LocalisedName}) n;

        -- A re-pricing for the proposal's attempt is its acceptance, applied before its own end arrives (ADR-416).
        SELECT TOP (1) pp.ProposalId, pp.Currency, pp.HeldTotalAmount, pp.TotalAmount, pp.HeldAuthorisationAmount,
            pp.AuthorisationAmount, pp.ExpiresAt, pp.Lines
        FROM bff.OrderPriceProposals pp
        INNER JOIN bff.Orders o
            ON o.OrderId = pp.OrderId
            AND o.CustomerId = @CustomerId
        WHERE pp.OrderId = @OrderId
            AND pp.ProposedAt IS NOT NULL
            AND pp.ClosedAt IS NULL
            AND pp.Attempt > o.PricedAttempt
        ORDER BY pp.Attempt DESC, pp.ProposedAt DESC, pp.ProposalId;
        """;

    /// <summary>What a stream asks each interval (ADR-108): one key read, and the detail only when this
    /// moved.</summary>
    private const string AsOfSql =
        """
        SELECT o.AsOf
        FROM bff.Orders o
        WHERE o.OrderId = @OrderId
            AND o.CustomerId = @CustomerId;
        """;

    public async Task<CursorPage<OrderSummary>> ListAsync(
        Guid customerId,
        string? cursor,
        int limit,
        string? locale,
        CancellationToken ct)
    {
        int take = OrderPage.Clamp(limit);
        (DateTimeOffset SortKey, Guid Id)? after = Cursor.Decode(cursor);

        using IDbConnection connection = connections.Create();

        // One extra row says whether a next page exists, without a COUNT(*).
        List<OrderReadRow> rows = (await connection.QueryAsync<OrderReadRow>(
            new CommandDefinition(
                after is null ? FirstPageSql : AfterPageSql,
                new
                {
                    CustomerId = customerId,
                    Take = take + 1,
                    AfterFirstSeenAt = after?.SortKey,
                    AfterId = after?.Id
                },
                cancellationToken: ct))).AsList();

        bool hasMore = rows.Count > take;
        List<OrderReadRow> page = hasMore ? rows.GetRange(0, take) : rows;

        ILookup<Guid, OrderLineReadRow> lines = await PageLinesAsync(connection, page, locale, ct);

        OrderSummary[] items = [.. page.Select(row => OrderView.Summary(row, [.. lines[row.OrderId]]))];

        string? next = hasMore ? Cursor.Encode(page[^1].FirstSeenAt, page[^1].OrderId) : null;

        return new CursorPage<OrderSummary>(items, next);
    }

    public async Task<Result<OrderDetail>> FindAsync(
        Guid customerId,
        Guid orderId,
        string? locale,
        CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        using SqlMapper.GridReader grid = await connection.QueryMultipleAsync(
            new CommandDefinition(
                DetailSql,
                new { OrderId = orderId, CustomerId = customerId, Locale = locale, Language = LanguageOf(locale) },
                cancellationToken: ct));

        OrderReadRow? row = await grid.ReadSingleOrDefaultAsync<OrderReadRow>();
        List<OrderLineReadRow> lines = (await grid.ReadAsync<OrderLineReadRow>()).AsList();
        List<OrderProposalReadRow> proposal = (await grid.ReadAsync<OrderProposalReadRow>()).AsList();
        OrderPriceProposalReadRow? price = await grid.ReadSingleOrDefaultAsync<OrderPriceProposalReadRow>();

        return row is null
            ? Result.Failure<OrderDetail>(OrderReadErrors.NotFound)
            : Result.Success(OrderView.Detail(row, lines, proposal, price));
    }

    /// <summary>The row's <c>AsOf</c> alone, filtered on id and customer; null for none, as <see cref="FindAsync"/>
    /// is.</summary>
    public async Task<DateTimeOffset?> AsOfAsync(Guid customerId, Guid orderId, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        return await connection.QuerySingleOrDefaultAsync<DateTimeOffset?>(
            new CommandDefinition(
                AsOfSql,
                new { OrderId = orderId, CustomerId = customerId },
                cancellationToken: ct));
    }

    private static async Task<ILookup<Guid, OrderLineReadRow>> PageLinesAsync(
        IDbConnection connection,
        List<OrderReadRow> page,
        string? locale,
        CancellationToken ct)
    {
        // A first request from a buyer with no orders is ordinary, and its lines can only be none.
        if (page.Count == 0)
            return Array.Empty<OrderLineReadRow>().ToLookup(line => line.OrderId);

        IEnumerable<OrderLineReadRow> lines = await connection.QueryAsync<OrderLineReadRow>(
            new CommandDefinition(
                PageLinesSql,
                new
                {
                    OrderIds = JsonSerializer.Serialize(page.Select(row => row.OrderId)),
                    Locale = locale,
                    Language = LanguageOf(locale)
                },
                cancellationToken: ct));

        return lines.ToLookup(line => line.OrderId);
    }

    /// <summary>A tag's language subtag, so <c>de-AT</c> reads a name stored under <c>de</c>; null for none.</summary>
    private static string? LanguageOf(string? locale) =>
        locale?.Split('-', 2)[0] is { Length: > 0 } language ? language : null;
}
