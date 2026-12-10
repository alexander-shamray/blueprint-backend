using System.Data;
using Common.Application;
using Common.Domain;
using Dapper;
using Ordering.Application.Orders;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Persistence;

/// <summary>§6.4's price reader, over a local projection, so Catalog being down stops no order (ADR-002).</summary>
/// <remarks>
/// A product with no row in the asked-for currency is refused as unavailable, which §6.6 names, and so is a
/// suspended one (ADR-291). One with no unit row is a piece, as every product before the table was (ADR-311).
/// </remarks>
internal sealed class ProjectedPriceReader(IDbConnectionFactory connections) : IProductPriceReader
{
    private const string Sql =
        """
        SELECT
            p.ProductId,
            p.Amount,
            p.Currency,
            Unit = COALESCE(u.Unit, @Piece),
            QuantityStep = COALESCE(u.QuantityStep, 1),
            QuantityTolerance = COALESCE(u.QuantityTolerance, 0)
        FROM ordering.ProductPrices AS p
            LEFT JOIN ordering.ProductUnits AS u
                ON u.ProductId = p.ProductId
        WHERE p.ProductId IN @ProductIds
            AND p.Currency = @Currency
            AND p.IsAvailable = 1
            AND NOT EXISTS (
                SELECT 1
                FROM ordering.ProductSuspensions AS s
                WHERE s.ProductId = p.ProductId
                    AND s.IsSuspended = 1);
        """;

    public async Task<IReadOnlyDictionary<ProductId, PricedProduct>> GetAsync(
        IReadOnlyCollection<ProductId> productIds,
        string currency,
        CancellationToken ct)
    {
        // An optimisation, not a repair: Dapper expands an empty list to a valid query returning nothing.
        if (productIds.Count == 0)
            return new Dictionary<ProductId, PricedProduct>();

        using IDbConnection connection = connections.Create();

        // Upper-cased, as the projection writes it, so a lower-case request cannot depend on collation (§6.4).
        IEnumerable<PriceRow> rows = await connection.QueryAsync<PriceRow>(
            new CommandDefinition(
                Sql,
                new
                {
                    ProductIds = productIds.Select(p => p.Value),
                    Currency = currency.ToUpperInvariant(),
                    Piece = UnitsOfMeasure.Piece
                },
                cancellationToken: ct));

        return rows.ToDictionary(
            r => new ProductId(r.ProductId),
            r => new PricedProduct(Money.Of(r.Amount, r.Currency), r.Unit, r.QuantityStep, r.QuantityTolerance));
    }

    /// <summary>Dapper's target; <c>Money.Of</c> is where the row becomes a value object, or throws.</summary>
    private sealed record PriceRow(
        Guid ProductId,
        decimal Amount,
        string Currency,
        string Unit,
        decimal QuantityStep,
        decimal QuantityTolerance);
}
