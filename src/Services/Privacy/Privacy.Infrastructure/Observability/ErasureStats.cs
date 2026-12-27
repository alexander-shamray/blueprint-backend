using System.Data;
using Common.Application;
using Dapper;

namespace Privacy.Infrastructure.Observability;

/// <summary><see cref="IErasureStats"/> over two aggregate queries, each bounded by a command timeout.</summary>
/// <remarks>It throws, and <see cref="ErasureMetrics"/> contains that into an absent series (§13.6).</remarks>
internal sealed class ErasureStats(IDbConnectionFactory connections, TimeProvider clock) : IErasureStats
{
    /// <summary>Bounds each statement, because gauge callbacks run on the metric reader's own thread.</summary>
    private const int CommandTimeoutSeconds = 2;

    // By the date as well as by the mark, so a request is counted while OverdueSweepService is off or failing.
    private const string OverdueSql =
        """
        SELECT COUNT(*)
        FROM privacy.ErasureRequests
        WHERE Status = 'Overdue'
            OR (Status = 'Open' AND DueAt <= @Now);
        """;

    // A holder in the request's set, as any amendment left it, with no answer that counts.
    private const string MissingSql =
        """
        SELECT Responder = holder.value, Requests = COUNT(*)
        FROM privacy.ErasureRequests request
        CROSS APPLY STRING_SPLIT(request.RespondersCsv, ',') holder
        WHERE (request.Status = 'Overdue'
                OR (request.Status = 'Open' AND request.DueAt <= @Now))
            AND NOT EXISTS (
                SELECT 1
                FROM privacy.ErasureCompletions answer
                WHERE answer.RequestId = request.RequestId
                    AND answer.Responder = holder.value
                    AND answer.Counted = 1)
        GROUP BY holder.value;
        """;

    public int OverdueCount()
    {
        using IDbConnection connection = connections.Create();

        return connection.ExecuteScalar<int>(
            OverdueSql,
            new { Now = clock.GetUtcNow() },
            commandTimeout: CommandTimeoutSeconds);
    }

    public IReadOnlyDictionary<string, int> OverdueMissingByResponder()
    {
        using IDbConnection connection = connections.Create();

        return connection
            .Query<(string Responder, int Requests)>(
                MissingSql,
                new { Now = clock.GetUtcNow() },
                commandTimeout: CommandTimeoutSeconds)
            .ToDictionary(row => row.Responder, row => row.Requests);
    }
}
