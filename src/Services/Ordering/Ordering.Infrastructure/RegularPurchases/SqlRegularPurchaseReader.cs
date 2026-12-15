using System.Data;
using Common.Application;
using Common.Domain;
using Dapper;
using Ordering.Application.RegularPurchases;
using Ordering.Domain.Orders;
using Ordering.Domain.RegularPurchases;

namespace Ordering.Infrastructure.RegularPurchases;

internal sealed class SqlRegularPurchaseReader(IDbConnectionFactory connections) : IRegularPurchaseReader
{
    private const string Sql =
        """
        SELECT COUNT(*)
        FROM ordering.RegularPurchaseOptOuts
        WHERE CustomerId = @Customer;

        SELECT
            r.ProductId,
            r.PurchaseDays,
            r.FirstBoughtAt,
            r.LastBoughtAt,
            r.LastQuantity,
            r.RunsOutAt,
            n.Name,
            Unit = COALESCE(u.Unit, @Piece)
        FROM ordering.RegularPurchases AS r
            LEFT JOIN ordering.Products AS n
                ON n.ProductId = r.ProductId
            LEFT JOIN ordering.ProductUnits AS u
                ON u.ProductId = r.ProductId
        WHERE r.CustomerId = @Customer
        ORDER BY r.RunsOutAt, r.ProductId;
        """;

    public async Task<RegularPurchaseProfile> GetAsync(CustomerId customer, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();
        using SqlMapper.GridReader results = await connection.QueryMultipleAsync(
            new CommandDefinition(
                Sql,
                new { Customer = customer.Value, UnitsOfMeasure.Piece },
                cancellationToken: ct));

        bool recorded = await results.ReadSingleAsync<int>() == 0;
        IEnumerable<ProfileRow> rows = await results.ReadAsync<ProfileRow>();

        return new RegularPurchaseProfile(
            recorded,
            [
                .. rows.Select(r => new NamedRegularPurchase(
                    new RegularPurchase(
                        new ProductId(r.ProductId),
                        r.PurchaseDays,
                        r.FirstBoughtAt,
                        r.LastBoughtAt,
                        r.LastQuantity,
                        r.RunsOutAt),
                    r.Name,
                    r.Unit))
            ]);
    }

    private sealed record ProfileRow(
        Guid ProductId,
        int PurchaseDays,
        DateTimeOffset FirstBoughtAt,
        DateTimeOffset LastBoughtAt,
        decimal LastQuantity,
        DateTimeOffset RunsOutAt,
        string? Name,
        string Unit);
}
