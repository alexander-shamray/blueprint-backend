using System.Data;
using Common.Application;
using Dapper;
using Exchange.Domain.Sales;

namespace Exchange.Application.Flows.GetStatus;

/// <summary>§6.5's read side over the flows, the journal and the sales.</summary>
public sealed class GetStatusHandler(IDbConnectionFactory connections, ExchangeSwitch exchange)
    : IQueryHandler<GetStatusQuery, ExchangeStatus>
{
    private const string FlowsSql =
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

    private const string WaitingSql =
        """
        SELECT COUNT(*)
        FROM exchange.SaleOrders
        WHERE AwaitsDocuments = 1;
        """;

    // A document refused here for its product was never sent, so nobody answered for it (ADR-370).
    private const string SalesSql =
        $"""
        SELECT
            LocationId     = l.LocationId,
            Code           = l.Code,
            LastNumber     = l.LastNumber,
            LastAnswered   = (
                SELECT MAX(d.Number)
                FROM exchange.SaleDocuments d
                WHERE d.LocationId = l.LocationId
                    AND d.State <> N'Queued'
                    AND ISNULL(d.RefusalReason, N'') <> N'{SaleRefusal.ProductUnknown}'),
            CountedThrough = l.CountedThrough,
            Unsent         = u.Unsent,
            OldestUnsentAt = u.OldestUnsentAt,
            FailingSince   = l.FailingSince,
            OpenRefusals   = (
                SELECT COUNT(*)
                FROM exchange.SaleDocuments d
                WHERE d.LocationId = l.LocationId
                    AND d.RefusalReason IS NOT NULL
                    AND d.State IN (N'Refused', N'Accepted'))
        FROM exchange.SaleLanes l
            CROSS APPLY (
                SELECT Unsent = COUNT(*), OldestUnsentAt = MIN(d.WrittenAt)
                FROM exchange.SaleDocuments d
                WHERE d.LocationId = l.LocationId
                    AND d.State = N'Queued'
            ) u
        ORDER BY l.Code;
        """;

    public async Task<ExchangeStatus> HandleAsync(GetStatusQuery query, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        IEnumerable<FlowStatus> flows =
            await connection.QueryAsync<FlowStatus>(new CommandDefinition(FlowsSql, cancellationToken: ct));
        int waiting =
            await connection.ExecuteScalarAsync<int>(new CommandDefinition(WaitingSql, cancellationToken: ct));
        IEnumerable<SalesStatus> sales =
            await connection.QueryAsync<SalesStatus>(new CommandDefinition(SalesSql, cancellationToken: ct));

        return new ExchangeStatus(exchange.On, flows.AsList(), waiting, sales.AsList());
    }
}
