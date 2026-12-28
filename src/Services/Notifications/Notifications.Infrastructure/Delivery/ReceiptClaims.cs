using System.Data;
using Common.Application;
using Common.Infrastructure.Outbox;
using Dapper;
using Microsoft.Extensions.Options;

namespace Notifications.Infrastructure.Delivery;

/// <summary>ADR-052's lease and backoff over accepted texts, in <see cref="SendClaims"/>' shape (ADR-294).</summary>
internal sealed class ReceiptClaims(IDbConnectionFactory connections, IOptions<SendPacingOptions> pacing)
{
    /// <summary>An accepted text due and unleased; the first line repeats the claim index's filter.</summary>
    internal const string Claimable =
        """
        Status = 'Accepted'
            AND NextAttemptAt <= SYSDATETIMEOFFSET()
            AND (LockedUntil IS NULL OR LockedUntil < SYSDATETIMEOFFSET())
        """;

    // One statement selects and leases, so two replicas cannot read one text at once; the index is named for
    // SendClaims' reason (ADR-175), and a text whose provider's breaker is open is left out by its lane (ADR-296).
    private static readonly string ClaimSql =
        $"""
        WITH claimable AS (
            SELECT TOP (@BatchSize) *
            FROM notifications.NotificationLog WITH (UPDLOCK, READPAST, ROWLOCK, INDEX(IX_NotificationLog_ReceiptClaim))
            WHERE {Claimable}
                AND {SendClaims.Lane} NOT IN @Parked
            ORDER BY NextAttemptAt
        )
        UPDATE claimable
        SET LockedUntil = DATEADD(second, @LeaseSeconds, SYSDATETIMEOFFSET())
        OUTPUT inserted.NotificationId, inserted.OrderId, inserted.CustomerId, inserted.TemplateKey,
            inserted.Parameters, inserted.ConsentEntryId, inserted.CreatedAt, inserted.TraceParent,
            inserted.TraceState, inserted.LockedUntil, inserted.FellBack;
        """;

    // The send's ladder, for SendClaims' reasons, never below the poll interval the document promises a provider; the
    // reads end at the worker's horizon, never at a count.
    private static readonly string BackOffSql =
        $"""
        UPDATE notifications.NotificationLog
        SET
            Attempts      = Attempts + 1,
            LockedUntil   = NULL,
            NextAttemptAt = DATEADD(
                second,
                (SELECT MAX(Delay) FROM (VALUES
                    (POWER(2, CASE WHEN Attempts > {OutboxDispatcher.BackoffAttemptCap}
                                   THEN {OutboxDispatcher.BackoffAttemptCap}
                                   ELSE Attempts END) * {OutboxDispatcher.BackoffBaseSeconds}),
                    ({(int)SmsReceiptWorker.PollInterval.TotalSeconds})) AS ladder(Delay)),
                SYSDATETIMEOFFSET())
        WHERE NotificationId = @NotificationId
            AND Status = 'Accepted'
            AND LockedUntil = @Lease;
        """;

    /// <summary>Leases the accepted texts whose next read is due, but <paramref name="parked"/>'s.</summary>
    public async Task<IReadOnlyList<ReceiptWork>> ClaimAsync(IReadOnlyList<string> parked, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();
        SendPacingOptions pace = pacing.Value;

        return
        [
            .. await connection.QueryAsync<ReceiptWork>(
                new CommandDefinition(
                    ClaimSql,
                    new
                    {
                        Parked = parked,
                        BatchSize = pace.ReceiptClaimBatchSize,
                        LeaseSeconds = pace.ReceiptLeaseSeconds
                    },
                    cancellationToken: ct))
        ];
    }

    /// <summary>Backs the row off, if it is still under <paramref name="lease"/>; true when it was.</summary>
    public Task<bool> BackOffAsync(Guid notificationId, DateTimeOffset lease, CancellationToken ct) =>
        SendClaims.BackOffAsync(connections, BackOffSql, notificationId, lease, ct);
}
