using System.Data;
using Common.Application;
using Dapper;

namespace Inventory.Application.Locations.GetLocations;

/// <summary>§6.5's read side over the write table, in the order locations are tried.</summary>
public sealed class GetLocationsHandler(IDbConnectionFactory connections)
    : IQueryHandler<GetLocationsQuery, IReadOnlyList<LocationDto>>
{
    private const string Sql =
        """
        SELECT
            LocationId  = l.Id,
            Code        = l.Code,
            Name        = l.Name,
            Rank        = l.Rank,
            Enabled     = l.Enabled,
            StockSource = l.StockSource,
            StockAsOf   = l.StockAsOf
        FROM inventory.Locations l
        ORDER BY l.Rank, l.Code;
        """;

    public async Task<IReadOnlyList<LocationDto>> HandleAsync(GetLocationsQuery query, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        return (await connection.QueryAsync<LocationDto>(new CommandDefinition(Sql, cancellationToken: ct))).AsList();
    }
}
