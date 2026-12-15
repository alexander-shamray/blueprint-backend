using System.Text.Json;
using Common.Domain;
using Common.Infrastructure.Persistence;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Ordering.Application.RegularPurchases;
using Ordering.Domain.Orders;
using Ordering.Domain.RegularPurchases;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure.RegularPurchases;

internal sealed class SqlRegularPurchaseStore(OrderingDbContext db) : IRegularPurchaseStore
{
    /// <summary>The most orders whose lines are read for one profile, the newest. Finding them still looks at each
    /// order the customer has placed.</summary>
    public const int MaxOrders = 500;

    /// <summary>Paid for, or held to be, and not cancelled since.</summary>
    private static readonly string[] Bought =
    [
        nameof(OrderStatus.Confirmed),
        nameof(OrderStatus.Packed),
        nameof(OrderStatus.Shipped),
        nameof(OrderStatus.Delivered)
    ];

    private const string CustomerOfSql = "SELECT CustomerId FROM ordering.Orders WHERE Id = @Order;";

    // What each line holds, so a product packed in place of another counts as the one the customer got (ADR-334).
    private const string PurchasesSql =
        """
        WITH Recent AS (
            SELECT TOP (@MaxOrders) Id, PlacedAt
            FROM ordering.Orders
            WHERE CustomerId = @Customer
                AND PlacedAt >= @Since
                AND Status IN @Bought
            ORDER BY PlacedAt DESC
        ),
        Days AS (
            SELECT
                l.ProductId,
                BoughtAt = MAX(r.PlacedAt),
                Quantity = SUM(l.Quantity),
                DayCount = COUNT(*) OVER (PARTITION BY l.ProductId)
            FROM Recent AS r
                INNER JOIN ordering.OrderLines AS l
                    ON l.OrderId = r.Id
            WHERE l.Quantity > 0
            GROUP BY l.ProductId, CAST(SWITCHOFFSET(r.PlacedAt, 0) AS date)
        )
        SELECT ProductId, BoughtAt, Quantity
        FROM Days
        WHERE DayCount >= @MinDays;
        """;

    private static readonly string ReplaceSql =
        $"""
        DELETE FROM ordering.RegularPurchases
        WHERE CustomerId = @Customer;

        INSERT INTO ordering.RegularPurchases
            (CustomerId, ProductId, PurchaseDays, FirstBoughtAt, LastBoughtAt, LastQuantity, RunsOutAt)
        SELECT @Customer, ProductId, PurchaseDays, FirstBoughtAt, LastBoughtAt, LastQuantity, RunsOutAt
        FROM OPENJSON(@Rows) WITH (
            ProductId uniqueidentifier,
            PurchaseDays int,
            FirstBoughtAt datetimeoffset(7),
            LastBoughtAt datetimeoffset(7),
            LastQuantity decimal({QuantityColumn.Precision}, {UnitsOfMeasure.MaxDecimalPlaces}),
            RunsOutAt datetimeoffset(7)
        );
        """;

    private const string IsSwitchedOffSql =
        "SELECT COUNT(*) FROM ordering.RegularPurchaseOptOuts WHERE CustomerId = @Customer;";

    private const string SwitchOffSql =
        """
        INSERT INTO ordering.RegularPurchaseOptOuts (CustomerId, SwitchedOffAt, ErasedUnder)
        SELECT @Customer, @At, @ErasedUnder
        WHERE NOT EXISTS (
            SELECT 1
            FROM ordering.RegularPurchaseOptOuts
            WHERE CustomerId = @Customer);
        """;

    private const string SwitchOnSql = "DELETE FROM ordering.RegularPurchaseOptOuts WHERE CustomerId = @Customer;";

    public async Task<CustomerId?> CustomerOfAsync(OrderId order, CancellationToken ct)
    {
        Guid? customer = await db.Database.GetDbConnection().QuerySingleOrDefaultAsync<Guid?>(
            Command(CustomerOfSql, new { Order = order.Value }, ct));

        // The empty id is what an erasure leaves.
        return customer is { } id && id != Guid.Empty ? new CustomerId(id) : null;
    }

    public async Task<IReadOnlyList<PurchaseDay>> GetPurchasesAsync(
        CustomerId customer,
        DateTimeOffset since,
        int minDays,
        CancellationToken ct)
    {
        IEnumerable<PurchaseRow> rows = await db.Database.GetDbConnection().QueryAsync<PurchaseRow>(
            Command(
                PurchasesSql,
                new { Customer = customer.Value, Since = since, MinDays = minDays, MaxOrders, Bought },
                ct));

        return [.. rows.Select(r => new PurchaseDay(new ProductId(r.ProductId), r.BoughtAt, r.Quantity))];
    }

    public Task ReplaceAsync(CustomerId customer, IReadOnlyList<RegularPurchase> purchases, CancellationToken ct) =>
        ExecuteAsync(
            ReplaceSql,
            new
            {
                Customer = customer.Value,
                Rows = JsonSerializer.Serialize(
                    purchases.Select(p => new
                    {
                        ProductId = p.Product.Value,
                        PurchaseDays = p.Days,
                        p.FirstBoughtAt,
                        p.LastBoughtAt,
                        p.LastQuantity,
                        p.RunsOutAt
                    }))
            },
            ct);

    public async Task<bool> IsSwitchedOffAsync(CustomerId customer, CancellationToken ct) =>
        await db.Database.GetDbConnection().ExecuteScalarAsync<int>(
            Command(IsSwitchedOffSql, new { Customer = customer.Value }, ct)) > 0;

    public Task SwitchOffAsync(
        CustomerId customer,
        IReadOnlyList<Guid> erasedUnder,
        DateTimeOffset at,
        CancellationToken ct) =>
        ExecuteAsync(
            SwitchOffSql,
            new { Customer = customer.Value, At = at, ErasedUnder = JsonSerializer.Serialize(erasedUnder) },
            ct);

    public Task SwitchOnAsync(CustomerId customer, CancellationToken ct) =>
        ExecuteAsync(SwitchOnSql, new { Customer = customer.Value }, ct);

    private Task<int> ExecuteAsync(string sql, object parameters, CancellationToken ct) =>
        db.Database.GetDbConnection().ExecuteAsync(Command(sql, parameters, ct));

    private CommandDefinition Command(string sql, object parameters, CancellationToken ct)
    {
        // As in EfUnitOfWork.ExecuteRawAsync: with no transaction, a write would autocommit outside the unit.
        IDbContextTransaction current = db.Database.CurrentTransaction ?? throw new InvalidOperationException(
            "A customer's regular purchases are derived only inside the unit of work's transaction (§6.3).");

        return new CommandDefinition(sql, parameters, current.GetDbTransaction(), cancellationToken: ct);
    }

    private sealed record PurchaseRow(Guid ProductId, DateTimeOffset BoughtAt, decimal Quantity);
}
