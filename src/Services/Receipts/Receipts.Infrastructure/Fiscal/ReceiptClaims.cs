using System.Data;
using Common.Application;
using Common.Infrastructure.Outbox;
using Dapper;

namespace Receipts.Infrastructure.Fiscal;

/// <summary>One leased receipt, when it was first asked for, the trace it fell due in, and the fiscal channel it was
/// given to, or null before it was put to one.</summary>
internal sealed record ReceiptWork(
    Guid ReceiptId,
    Guid OrderId,
    DateTimeOffset FirstAskedAt,
    DateTimeOffset LockedUntil,
    string? TraceParent,
    string? TraceState,
    string? FiscalChannel);

/// <summary>The lease and the backoff over the pending receipts, in <see cref="OutboxDispatcher"/>'s shape.</summary>
internal sealed class ReceiptClaims(IDbConnectionFactory connections)
{
    /// <summary>Small enough that the last row's call ends inside <see cref="LeaseSeconds"/>.</summary>
    internal const int BatchSize = 3;

    internal const int LeaseSeconds = 60;

    // A refund's receipt names its sale's, so it waits until that one is issued (ADR-357). READPAST skips a row
    // another replica holds, a sale being ended now included.
    private static readonly string ClaimSql =
        $"""
        WITH claimable AS (
            SELECT TOP ({BatchSize}) r.*
            FROM receipts.Receipts r WITH (UPDLOCK, READPAST, ROWLOCK)
            WHERE r.State = 'Pending'
                AND r.NextAttemptAt <= SYSDATETIMEOFFSET()
                AND (r.LockedUntil IS NULL OR r.LockedUntil < SYSDATETIMEOFFSET())
                AND (
                    r.Kind = 'Sale'
                    OR EXISTS (
                        SELECT 1
                        FROM receipts.Receipts s WITH (READPAST)
                        WHERE s.OrderId = r.OrderId
                            AND s.Kind = 'Sale'
                            AND s.State = 'Issued'))
            ORDER BY r.NextAttemptAt
        )
        UPDATE claimable
        SET
            LockedUntil  = DATEADD(second, {LeaseSeconds}, SYSDATETIMEOFFSET()),
            FirstAskedAt = COALESCE(FirstAskedAt, SYSDATETIMEOFFSET())
        OUTPUT
            inserted.ReceiptId,
            inserted.OrderId,
            inserted.FirstAskedAt,
            inserted.LockedUntil,
            inserted.TraceParent,
            inserted.TraceState,
            inserted.FiscalChannel;
        """;

    // The dispatcher's ladder, read from its constants so the two cannot drift. No count ends it: the age does.
    // On the lease, so a pass that outlived its own moves nothing a later one holds.
    private static readonly string BackOffSql =
        $"""
        UPDATE receipts.Receipts
        SET
            Attempts      = Attempts + 1,
            LockedUntil   = NULL,
            NextAttemptAt = DATEADD(
                second,
                POWER(2, CASE WHEN Attempts > {OutboxDispatcher.BackoffAttemptCap}
                              THEN {OutboxDispatcher.BackoffAttemptCap}
                              ELSE Attempts END) * {OutboxDispatcher.BackoffBaseSeconds},
                SYSDATETIMEOFFSET())
        WHERE ReceiptId = @ReceiptId
            AND LockedUntil = @LockedUntil;
        """;

    private const string GiveSql =
        """
        UPDATE receipts.Receipts
        SET FiscalChannel = @Channel
        WHERE ReceiptId = @ReceiptId
            AND LockedUntil = @LockedUntil;
        """;

    public async Task<IReadOnlyList<ReceiptWork>> ClaimAsync(CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        return [.. await connection.QueryAsync<ReceiptWork>(new CommandDefinition(ClaimSql, cancellationToken: ct))];
    }

    /// <summary>Keeps the channel a receipt is put to, before it is asked: its key is that channel's alone (ADR-363).
    /// </summary>
    public async Task GiveAsync(ReceiptWork work, string channel, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        int given = await connection.ExecuteAsync(
            new CommandDefinition(
                GiveSql,
                new { Channel = channel, work.ReceiptId, work.LockedUntil },
                cancellationToken: ct));
        if (given == 0)
            throw new InvalidOperationException("The receipt's lease lapsed before it was put to a fiscal channel.");
    }

    public async Task BackOffAsync(ReceiptWork work, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        await connection.ExecuteAsync(
            new CommandDefinition(BackOffSql, new { work.ReceiptId, work.LockedUntil }, cancellationToken: ct));
    }
}
