namespace Catalog.Application.Products.GetPrices;

/// <summary>Exactly the shape the pricing hop needs (§6.5), with the price as its two column values.</summary>
public sealed record ProductPriceDto(
    Guid ProductId,
    string Name,
    decimal Amount,
    string Currency,
    string Unit,
    decimal QuantityStep,
    decimal QuantityTolerance)
{
    /// <summary>The one read of this shape, which <c>SearchPrices</c> makes too (ADR-351).</summary>
    internal const string Sql =
        """
        SELECT
            ProductId         = p.Id,
            Name              = p.Name,
            Amount            = p.PriceAmount,
            Currency          = p.PriceCurrency,
            Unit              = p.Unit,
            QuantityStep      = p.QuantityStep,
            QuantityTolerance = p.QuantityTolerance
        FROM catalog.Products p
        WHERE p.Id IN @ProductIds
            AND p.PriceCurrency = @Currency
            AND p.WithdrawnAt IS NULL
            AND p.Status = 'Published';
        """;
}
