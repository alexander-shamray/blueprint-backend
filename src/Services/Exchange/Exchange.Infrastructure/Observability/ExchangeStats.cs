using System.Data;
using Common.Application;
using Dapper;
using Exchange.Domain.Flows;
using Exchange.Infrastructure.Import;
using Microsoft.Extensions.Options;

namespace Exchange.Infrastructure.Observability;

/// <summary><see cref="IExchangeStats"/> over one aggregate query a question, each bounded by a command timeout.
/// </summary>
/// <remarks>It throws, and <see cref="ExchangeMetrics"/> contains that into an absent series (§13.6).</remarks>
internal sealed class ExchangeStats(
    IDbConnectionFactory connections,
    IOptions<ImportOptions> options,
    TimeProvider clock) : IExchangeStats
{
    /// <summary>Past the longest wait <see cref="Export.SaleTurns"/> puts between two tries, so one failure is not yet
    /// late.</summary>
    internal static readonly TimeSpan SaleOverdueAfter = TimeSpan.FromMinutes(15);

    /// <summary>Bounds each statement, because gauge callbacks run on the metric reader's own thread.</summary>
    private const int CommandTimeoutSeconds = 2;

    // A first read has no end to go by, so it counts from the flow's first try. One that has had no page counts for
    // products and prices only while it still fails: a connector that was down may turn out never to offer them.
    // With no lease row no cycle has ever run, so nothing has been read and every flow is stale.
    private const string StaleSql =
        """
        SELECT
            What = LOWER(v.Kind),
            Found = CASE WHEN EXISTS (SELECT 1 FROM exchange.ImportLeases) THEN COUNT(f.Id) ELSE 1 END
        FROM (VALUES (N'Products', @Products), (N'Prices', @Prices), (N'Stock', @Stock)) v (Kind, Before)
        LEFT JOIN exchange.ImportFlows f
            ON f.Kind = v.Kind
            AND COALESCE(
                f.LastReadAt,
                CASE WHEN f.Kind = N'Stock' OR f.FullStartedAt IS NOT NULL OR f.LastFailedAt >= v.Before
                    THEN f.FirstTriedAt END) < v.Before
        GROUP BY v.Kind;
        """;

    // A stock flow's key goes on with its location (FlowKey).
    private const string RefusalsSql =
        """
        SELECT What = v.Flow, Found = COUNT(r.Id)
        FROM (VALUES ('products'), ('prices'), ('stock')) v (Flow)
        LEFT JOIN exchange.Refusals r
            ON r.Flow LIKE v.Flow + '%'
        GROUP BY v.Flow;
        """;

    // The states are literals, as the filters of the indexes these read are.
    private const string OverdueSql =
        """
        SELECT What = 'order', Found = COUNT(*)
        FROM exchange.SaleOrders
        WHERE AwaitsDocuments = 1
            AND PackedAt < @Before
        UNION ALL
        SELECT 'document', COUNT(*)
        FROM exchange.SaleDocuments
        WHERE State = N'Queued'
            AND WrittenAt < @Before
        UNION ALL
        SELECT 'status', COUNT(*)
        FROM exchange.SaleDocuments
        WHERE NextStatus IS NOT NULL
            AND NextStatusAt < @Before;
        """;

    private const string RefusedSql =
        """
        SELECT COUNT(*)
        FROM exchange.SaleDocuments
        WHERE RefusalReason IS NOT NULL
            AND State IN (N'Refused', N'Accepted');
        """;

    public IReadOnlyList<Counted> StaleFlows() =>
        Query(
            StaleSql,
            new
            {
                Products = StaleBefore(FlowKind.Products),
                Prices = StaleBefore(FlowKind.Prices),
                Stock = StaleBefore(FlowKind.Stock)
            });

    public IReadOnlyList<Counted> OpenRefusals() => Query(RefusalsSql);

    public IReadOnlyList<Counted> OverdueSales() =>
        Query(OverdueSql, new { Before = clock.GetUtcNow() - SaleOverdueAfter });

    public int RefusedDocuments()
    {
        using IDbConnection connection = connections.Create();

        return connection.ExecuteScalar<int>(RefusedSql, commandTimeout: CommandTimeoutSeconds);
    }

    private DateTimeOffset StaleBefore(FlowKind kind) => clock.GetUtcNow() - options.Value.StaleAfter(kind);

    private List<Counted> Query(string sql, object? parameters = null)
    {
        using IDbConnection connection = connections.Create();

        return connection.Query<Counted>(sql, parameters, commandTimeout: CommandTimeoutSeconds).AsList();
    }
}
