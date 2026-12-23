using System.Data;
using Common.Application;
using Dapper;

namespace Exchange.Application.Flows.GetStatus;

/// <summary>§6.5's read side over the flows and the journal.</summary>
public sealed class GetStatusHandler(IDbConnectionFactory connections, ExchangeSwitch exchange)
    : IQueryHandler<GetStatusQuery, ExchangeStatus>
{
    private const string Sql =
        """
        SELECT
            Flow            = LOWER(f.Kind),
            LocationId      = f.LocationId,
            LastReadAt      = f.LastReadAt,
            LastFullAt      = f.LastFullAt,
            FullRequestedAt = f.FullRequestedAt,
            FullUnderWay    = f.[Full],
            FailingSince    = f.FailingSince,
            OpenRefusals    = (SELECT COUNT(*) FROM exchange.Refusals r WHERE r.Flow = f.Id)
        FROM exchange.ImportFlows f
        ORDER BY f.Id;
        """;

    public async Task<ExchangeStatus> HandleAsync(GetStatusQuery query, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        return new ExchangeStatus(
            exchange.On,
            (await connection.QueryAsync<FlowStatus>(new CommandDefinition(Sql, cancellationToken: ct))).AsList());
    }
}
