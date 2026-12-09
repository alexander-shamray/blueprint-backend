using System.Data;
using System.Text;
using Common.Application;
using Dapper;
using Ordering.Application.Orders.PlaceOrder;

namespace Ordering.Application.Orders.GetOrders;

/// <summary>Staff's order list, read from §6.6's summaries and §9.6's review queue (ADR-274).</summary>
/// <remarks>The endpoint's policy has admitted the caller, so no row is narrowed to one (§11.4).</remarks>
public sealed class GetOrdersHandler(IDbConnectionFactory connections, ICurrentUser currentUser)
    : IQueryHandler<GetOrdersQuery, CursorPage<StaffOrderDto>>
{
    /// <summary>A claim read here and no endpoint's policy, since it decides a member and not admission.</summary>
    public const string PersonalDataPermission = "orders:personal-data";

    public const int DefaultLimit = 20;

    /// <summary>This read's own ceiling (§6.5): a larger <c>limit</c> is clamped to it, never refused.</summary>
    public const int MaxLimit = 100;

    private const string Columns =
        """
        SELECT TOP (@Take)
            OrderId       = s.OrderId,
            Status        = s.Status,
            Total         = s.TotalAmount,
            Currency      = s.Currency,
            LineCount     = s.LineCount,
            PlacedAt      = s.PlacedAt,
            UpdatedAt     = s.UpdatedAt,
            CancelReason  = s.CancelReason,
            ReviewReasons = (
                SELECT STRING_AGG(r.Reason, ',') WITHIN GROUP (ORDER BY r.RaisedAt, r.Reason)
                FROM ordering.OrderReviews r
                WHERE r.OrderId = s.OrderId)
        """;

    // A summary whose placement has not landed holds no total to show (§6.6).
    private const string WithoutBuyer =
        $"""
        {Columns}
        FROM ordering.OrderSummaries s
        WHERE s.PlacedAt IS NOT NULL
        """;

    private const string WithBuyer =
        $"""
        {Columns},
            CustomerId     = o.CustomerId,
            Line1          = o.ShipToLine1,
            Line2          = o.ShipToLine2,
            City           = o.ShipToCity,
            PostalCode     = o.ShipToPostalCode,
            Country        = o.ShipToCountry,
            Apartment      = o.ShipToApartment,
            Entrance       = o.ShipToEntrance,
            Floor          = o.ShipToFloor,
            EntryCode      = o.ShipToEntryCode,
            CourierComment = o.ShipToCourierComment,
            LeaveAtDoor    = o.ShipToLeaveAtDoor,
            Latitude       = o.ShipToLatitude,
            Longitude      = o.ShipToLongitude
        FROM ordering.OrderSummaries s
        LEFT JOIN ordering.Orders o
            ON o.Id = s.OrderId
        WHERE s.PlacedAt IS NOT NULL
        """;

    private const string UnderReview =
        """
        EXISTS (
                SELECT 1
                FROM ordering.OrderReviews r
                WHERE r.OrderId = s.OrderId)
        """;

    private const string AfterCursor =
        """

            AND s.PlacedAt <= @AfterPlacedAt
            AND (s.PlacedAt < @AfterPlacedAt OR s.OrderId < @AfterId)
        """;

    private const string Newest =
        """

        ORDER BY s.PlacedAt DESC, s.OrderId DESC;
        """;

    public async Task<CursorPage<StaffOrderDto>> HandleAsync(GetOrdersQuery query, CancellationToken ct)
    {
        int limit = Math.Clamp(query.Limit, 1, MaxLimit);

        // A position in the one order there is, so it holds whatever filters the next request sends (ADR-274).
        (DateTimeOffset PlacedAt, Guid Id)? after = Cursor.Decode(query.Cursor);
        bool showBuyer = currentUser.HasPermission(PersonalDataPermission);
        using IDbConnection connection = connections.Create();

        // One extra row says whether a next page exists, without a COUNT(*).
        List<OrderRow> rows = (await connection.QueryAsync<OrderRow>(
            new CommandDefinition(
                Sql(query, after?.PlacedAt, showBuyer),
                new
                {
                    Take = limit + 1,
                    // varchar, as the column is, so the comparison seeks its index rather than converting each row.
                    Status = new DbString { Value = query.Status, IsAnsi = true, Length = 32 },
                    query.PlacedFrom,
                    query.PlacedBefore,
                    query.OrderId,
                    AfterPlacedAt = after?.PlacedAt,
                    AfterId = after?.Id
                },
                cancellationToken: ct))).AsList();

        bool hasMore = rows.Count > limit;
        List<OrderRow> page = hasMore ? rows.GetRange(0, limit) : rows;
        StaffOrderDto[] items = [.. page.Select(row => row.ToDto())];
        string? next = hasMore ? Cursor.Encode(items[^1].PlacedAt, items[^1].OrderId) : null;

        return new CursorPage<StaffOrderDto>(items, next);
    }

    /// <summary>The statement naming only the filters asked for, since "@X IS NULL OR" cannot seek (ADR-179), and
    /// reading a buyer's columns only for a caller who may see them.</summary>
    internal static string Sql(GetOrdersQuery query, DateTimeOffset? afterPlacedAt, bool showBuyer)
    {
        StringBuilder sql = new(showBuyer ? WithBuyer : WithoutBuyer);

        if (query.OrderId is not null)
            AppendPredicate(sql, "s.OrderId = @OrderId");

        if (!string.IsNullOrEmpty(query.Status))
            AppendPredicate(sql, "s.Status = @Status");

        if (query.PlacedFrom is not null)
            AppendPredicate(sql, "s.PlacedAt >= @PlacedFrom");

        if (query.Review is { } review)
            AppendPredicate(sql, review ? UnderReview : "NOT " + UnderReview);

        // The lower of the two upper bounds implies the other, and one alone is the bound a seek ends on.
        if (afterPlacedAt is not null && !(query.PlacedBefore <= afterPlacedAt))
            sql.Append(AfterCursor);
        else if (query.PlacedBefore is not null)
            AppendPredicate(sql, "s.PlacedAt < @PlacedBefore");

        return sql.Append(Newest).ToString();
    }

    private static void AppendPredicate(StringBuilder sql, string predicate) =>
        sql.Append("\n    AND ").Append(predicate);

    /// <summary>The columns as selected; the buyer's columns stay null where the statement did not read them.</summary>
    private sealed record OrderRow
    {
        public Guid OrderId { get; init; }

        public string Status { get; init; } = null!;

        public decimal Total { get; init; }

        public string Currency { get; init; } = null!;

        public int LineCount { get; init; }

        public DateTimeOffset PlacedAt { get; init; }

        public DateTimeOffset UpdatedAt { get; init; }

        public string? CancelReason { get; init; }

        public string? ReviewReasons { get; init; }

        public Guid? CustomerId { get; init; }

        public string? Line1 { get; init; }

        public string? Line2 { get; init; }

        public string? City { get; init; }

        public string? PostalCode { get; init; }

        public string? Country { get; init; }

        public string? Apartment { get; init; }

        public string? Entrance { get; init; }

        public string? Floor { get; init; }

        public string? EntryCode { get; init; }

        public string? CourierComment { get; init; }

        public bool? LeaveAtDoor { get; init; }

        public decimal? Latitude { get; init; }

        public decimal? Longitude { get; init; }

        public StaffOrderDto ToDto() =>
            new(
                OrderId,
                Status,
                Total,
                Currency,
                LineCount,
                PlacedAt,
                UpdatedAt,
                CancelReason,
                ReviewReasons?.Split(',') ?? [],
                Buyer());

        // The empty id is an erased order's, which names nobody and keeps no address (§11.7).
        private OrderBuyerDto? Buyer() =>
            CustomerId is not { } customer || customer == Guid.Empty
                ? null
                : new OrderBuyerDto(
                    customer,
                    new AddressDto(
                        Line1!,
                        Line2,
                        City!,
                        PostalCode!,
                        Country!,
                        Apartment,
                        Entrance,
                        Floor,
                        EntryCode,
                        CourierComment,
                        LeaveAtDoor ?? false,
                        Latitude,
                        Longitude));
    }
}
