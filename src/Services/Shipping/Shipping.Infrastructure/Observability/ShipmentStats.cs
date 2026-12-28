using System.Data;
using Common.Application;
using Common.Infrastructure.Outbox;
using Dapper;
using Microsoft.Extensions.Caching.Memory;
using Shipping.Infrastructure.Fulfilment;
using Shipping.Infrastructure.Tracking;

namespace Shipping.Infrastructure.Observability;

/// <summary><see cref="IShipmentStats"/>, cached briefly in <see cref="OutboxStats"/>' shape.</summary>
/// <remarks>It throws; <see cref="ShipmentMetrics"/> contains that into an absent series (§13.6).</remarks>
internal sealed class ShipmentStats(IDbConnectionFactory connections) : IShipmentStats, IDisposable
{
    /// <summary>How long a booking may go unscanned: <c>OrderFulfilmentSaga.DespatchTimeoutDelay</c>.</summary>
    /// <remarks>From <c>CreatedAt</c>, the order's packing: its confirmation, where the saga's wait starts (§9.6),
    /// unless the packing step is on (ADR-314). Held equal to it by <c>DespatchBoundTests</c>; a shorter age is a
    /// collection time only the carrier could promise.</remarks>
    public static readonly TimeSpan FirstScanAge = TimeSpan.FromDays(3);

    /// <summary>Inside one export interval, so a repeat callback within it reuses the result.</summary>
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(5);

    /// <summary>Bounded, since a wait inside a gauge callback stalls every other callback in the pass.</summary>
    private const int CommandTimeoutSeconds = 2;

    /// <summary>Live rows past a worker's first failed pass (ADR-054); <c>Attempts</c> only if claimable.</summary>
    /// <remarks>Each half rides its claim's filtered index, as the table is never purged (§13.6); a row both passes
    /// failed on is one row of the <c>UNION</c>. A live row that was polled always has a <c>NextPollAt</c>.</remarks>
    private const string WaitingSql =
        """
        SELECT State = w.Status, Shipments = COUNT(*)
        FROM (
            SELECT Id, Status
            FROM shipping.Shipments
            WHERE NextPollAt IS NOT NULL
                AND TerminalAt IS NULL
                AND PollAttempts > 0
            UNION
            SELECT Id, Status
            FROM shipping.Shipments
            WHERE Status IN ('Pending', 'Booked')
                AND CancellationRefusedAt IS NULL
                AND TerminalAt IS NULL
                AND Attempts > 0
                AND (Status = 'Pending' OR CancellationRequestedAt IS NOT NULL)) w
        GROUP BY w.Status;
        """;

    // Each claim's own population, aged from when each row became due; NULL is no wait. Shipment.Cancel stamps
    // only CancellationRequestedAt, so a Booked row is due at the later of the two.
    private static readonly string FulfilmentOverdueSql =
        $"""
        SELECT DATEDIFF_BIG(
            millisecond,
            MIN(CASE WHEN CancellationRequestedAt > NextAttemptAt THEN CancellationRequestedAt ELSE NextAttemptAt END),
            SYSDATETIMEOFFSET()) / 1000.0
        FROM shipping.Shipments
        WHERE {FulfilmentClaims.Claimable};
        """;

    private static readonly string TrackingOverdueSql =
        $"""
        SELECT DATEDIFF_BIG(millisecond, MIN(NextPollAt), SYSDATETIMEOFFSET()) / 1000.0
        FROM shipping.Shipments
        WHERE {TrackingClaims.Claimable};
        """;

    // A cancellation awaiting the carrier's answer holds the parcel back; one it refused leaves the parcel moving.
    // Every Booked row has a NextPollAt, so this rides IX_Shipments_TrackingClaim, not an unpurged table (ADR-054).
    private const string UnscannedSql =
        """
        SELECT COUNT(*)
        FROM shipping.Shipments s
        WHERE s.NextPollAt IS NOT NULL
            AND s.Status = 'Booked'
            AND (s.CancellationRequestedAt IS NULL OR s.CancellationRefusedAt IS NOT NULL)
            AND s.CreatedAt < DATEADD(second, -@AgeSeconds, SYSDATETIMEOFFSET())
            AND NOT EXISTS (SELECT 1 FROM shipping.TrackingEvents e WHERE e.ShipmentId = s.Id);
        """;

    private readonly MemoryCache _cache = new(new MemoryCacheOptions());

    public IReadOnlyDictionary<string, int> Waiting() =>
        _cache.GetOrCreate(
            WaitingSql,
            entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = CacheFor;
                using IDbConnection connection = connections.Create();

                return connection
                    .Query<(string State, int Shipments)>(
                        new CommandDefinition(WaitingSql, commandTimeout: CommandTimeoutSeconds))
                    .ToDictionary(row => row.State, row => row.Shipments, StringComparer.Ordinal);
            })!;

    public double FulfilmentOverdueSeconds() => OverdueSeconds(FulfilmentOverdueSql);

    public double TrackingOverdueSeconds() => OverdueSeconds(TrackingOverdueSql);

    public int UnscannedCount() =>
        _cache.GetOrCreate(
            UnscannedSql,
            entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = CacheFor;
                using IDbConnection connection = connections.Create();

                return connection.ExecuteScalar<int>(
                    new CommandDefinition(
                        UnscannedSql,
                        new { AgeSeconds = (int)FirstScanAge.TotalSeconds },
                        commandTimeout: CommandTimeoutSeconds));
            });

    // Keyed by the statement; floored, as host-stamped instants meet the engine's clock.
    private double OverdueSeconds(string sql) =>
        _cache.GetOrCreate(
            sql,
            entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = CacheFor;
                using IDbConnection connection = connections.Create();

                return Math.Max(
                    0,
                    connection.ExecuteScalar<double?>(
                        new CommandDefinition(sql, commandTimeout: CommandTimeoutSeconds)) ?? 0);
            });

    public void Dispose() => _cache.Dispose();
}
