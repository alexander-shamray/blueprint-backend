using System.Data;
using Common.Application;
using Dapper;

namespace Catalog.Application.Products.Imports;

/// <summary>§6.5's read side over the write tables, one round trip for a whole page of identifiers.</summary>
public sealed class GetImportStatesHandler(IDbConnectionFactory connections)
    : IQueryHandler<GetImportStatesQuery, IReadOnlyDictionary<string, ImportState>>
{
    private const string Sql =
        """
        SELECT
            ExternalId                    = p.ExternalId,
            ProductId                     = p.Id,
            MinimumRemainingShelfLifeDays = p.MinimumRemainingShelfLifeDays,
            AccountingName                = p.AccountingName,
            Unit                          = p.Unit,
            SuspendedBySource             = p.SuspendedBySource,
            Withdrawn                     = CAST(CASE WHEN p.WithdrawnAt IS NULL THEN 0 ELSE 1 END AS bit),
            Amount                        = p.PriceAmount,
            Currency                      = p.PriceCurrency
        FROM catalog.Products p
        WHERE p.SellerId = @SellerId
            AND p.ExternalId IN @ExternalIds;

        SELECT b.ProductId, b.Barcode
        FROM catalog.Products p
        INNER JOIN catalog.ProductBarcodes b
            ON b.ProductId = p.Id
        WHERE p.SellerId = @SellerId
            AND p.ExternalId IN @ExternalIds;
        """;

    public async Task<IReadOnlyDictionary<string, ImportState>> HandleAsync(
        GetImportStatesQuery query,
        CancellationToken ct)
    {
        // An empty page is a legal request, answered without a round trip; the ceiling is the call's validator's.
        if (query.ExternalIds.Count == 0)
            return new Dictionary<string, ImportState>();

        using IDbConnection connection = connections.Create();
        using SqlMapper.GridReader results = await connection.QueryMultipleAsync(
            new CommandDefinition(
                Sql,
                new { query.SellerId, query.ExternalIds },
                cancellationToken: ct));

        List<ImportState> states = (await results.ReadAsync<ImportState>()).AsList();
        ILookup<Guid, string> barcodes = (await results.ReadAsync<(Guid ProductId, string Barcode)>())
            .ToLookup(row => row.ProductId, row => row.Barcode);

        return states.ToDictionary(
            state => state.ExternalId,
            state => state with { Barcodes = [.. barcodes[state.ProductId]] },
            StringComparer.Ordinal);
    }
}
