using System.Data;
using Common.Application;
using Common.Infrastructure.Outbox;
using Dapper;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Pricing;

/// <summary>One leased reservation and the call it is owed.</summary>
internal sealed record ReservationWork(
    Guid OrderId,
    string Owed,
    DateTimeOffset OwedSince,
    string? TraceParent,
    string? TraceState,
    DateTimeOffset LockedUntil)
{
    public ReservationCall Call => Enum.Parse<ReservationCall>(Owed);
}

/// <summary>The lease and the backoff over <see cref="PricingReservation"/>, in <see cref="OutboxDispatcher"/>'s
/// shape.</summary>
internal sealed class ReservationClaims(IDbConnectionFactory connections)
{
    /// <summary>Small enough that the last row's call ends inside <see cref="LeaseSeconds"/>.</summary>
    internal const int BatchSize = 10;

    internal const int LeaseSeconds = 60;

    private const string Unplaced =
        $"'{nameof(PricingReservationState.Asked)}', '{nameof(PricingReservationState.GivenBack)}'";

    private const string Confirmed =
        $"'{nameof(OrderStatus.Confirmed)}', '{nameof(OrderStatus.Packed)}', " +
        $"'{nameof(OrderStatus.Shipped)}', '{nameof(OrderStatus.Delivered)}'";

    private const string Due =
        "NextAttemptAt <= SYSDATETIMEOFFSET() AND (LockedUntil IS NULL OR LockedUntil < SYSDATETIMEOFFSET())";

    // What is owed is read off the order, so one confirmed or cancelled by any path is settled (ADR-352). The update
    // tests the row again under its lock, so one kept since the inner read is not given back. READPAST skips a row
    // another replica or a placement holds. A given-up commit claimed for its release is no longer a person's.
    private static readonly string ClaimSql =
        $"""
        UPDATE r
        SET
            State       = CASE r.State
                              WHEN '{nameof(PricingReservationState.Asked)}'
                                  THEN '{nameof(PricingReservationState.GivenBack)}'
                              WHEN '{nameof(PricingReservationState.CommitGivenUp)}'
                                  THEN '{nameof(PricingReservationState.Kept)}'
                              ELSE r.State
                          END,
            Attempts    = CASE WHEN r.Owed = d.Owed THEN r.Attempts ELSE 0 END,
            OwedSince   = CASE WHEN r.Owed = d.Owed THEN r.OwedSince ELSE SYSDATETIMEOFFSET() END,
            Owed        = d.Owed,
            LockedUntil = DATEADD(second, {LeaseSeconds}, SYSDATETIMEOFFSET())
        OUTPUT inserted.OrderId, inserted.Owed, inserted.OwedSince, inserted.TraceParent, inserted.TraceState,
            inserted.LockedUntil
        FROM ordering.PricingReservations r WITH (UPDLOCK, READPAST, ROWLOCK)
            INNER JOIN (
                SELECT TOP ({BatchSize})
                    p.OrderId,
                    p.State,
                    Owed = CASE
                               WHEN p.State IN ({Unplaced}) OR o.Status = '{nameof(OrderStatus.Cancelled)}'
                                   THEN '{nameof(ReservationCall.Release)}'
                               ELSE '{nameof(ReservationCall.Commit)}'
                           END
                FROM ordering.PricingReservations p WITH (READPAST)
                    LEFT JOIN ordering.Orders o
                        ON o.Id = p.OrderId
                WHERE {Due}
                    AND (
                        p.State IN ({Unplaced})
                        OR (p.State = '{nameof(PricingReservationState.Kept)}' AND o.Status IN ({Confirmed}))
                        OR (
                            p.State IN (
                                '{nameof(PricingReservationState.Kept)}',
                                '{nameof(PricingReservationState.Committed)}',
                                '{nameof(PricingReservationState.CommitGivenUp)}')
                            AND o.Status = '{nameof(OrderStatus.Cancelled)}'))
                ORDER BY p.NextAttemptAt
            ) d
                ON d.OrderId = r.OrderId
                    AND d.State = r.State
        WHERE {Due};
        """;

    // A shipped order is never cancelled (§5.4), so nothing more is owed to its reservation.
    private const string CloseSql =
        $"""
        DELETE TOP (500) r
        FROM ordering.PricingReservations r WITH (READPAST)
            INNER JOIN ordering.Orders o
                ON o.Id = r.OrderId
        WHERE r.State = '{nameof(PricingReservationState.Committed)}'
            AND o.Status IN ('{nameof(OrderStatus.Shipped)}', '{nameof(OrderStatus.Delivered)}');
        """;

    private const string MoveSql =
        """
        UPDATE ordering.PricingReservations
        SET
            State         = @State,
            Attempts      = 0,
            LockedUntil   = NULL,
            NextAttemptAt = SYSDATETIMEOFFSET()
        WHERE OrderId = @OrderId
            AND LockedUntil = @LockedUntil;
        """;

    private const string ReleasedSql =
        """
        DELETE FROM ordering.PricingReservations
        WHERE OrderId = @OrderId
            AND LockedUntil = @LockedUntil;
        """;

    // The dispatcher's ladder, read from its constants so the two cannot drift. No count ends it: the age does.
    private static readonly string FailSql =
        $"""
        UPDATE ordering.PricingReservations
        SET
            Attempts      = Attempts + 1,
            LockedUntil   = NULL,
            NextAttemptAt = DATEADD(
                second,
                POWER(2, CASE WHEN Attempts > {OutboxDispatcher.BackoffAttemptCap}
                              THEN {OutboxDispatcher.BackoffAttemptCap}
                              ELSE Attempts END) * {OutboxDispatcher.BackoffBaseSeconds},
                SYSDATETIMEOFFSET())
        WHERE OrderId = @OrderId
            AND LockedUntil = @LockedUntil;
        """;

    public async Task<IReadOnlyList<ReservationWork>> ClaimAsync(CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        return
        [
            .. await connection.QueryAsync<ReservationWork>(new CommandDefinition(ClaimSql, cancellationToken: ct))
        ];
    }

    public Task CloseAsync(CancellationToken ct) => ExecuteAsync(CloseSql, null, ct);

    public Task SettledAsync(ReservationWork work, CancellationToken ct) =>
        work.Call is ReservationCall.Commit
            ? MoveAsync(work, PricingReservationState.Committed, ct)
            : ExecuteAsync(ReleasedSql, Key(work), ct);

    /// <summary>Whether this pass still held the lease, so that one reservation is counted once.</summary>
    public Task<bool> GiveUpAsync(ReservationWork work, CancellationToken ct) =>
        MoveAsync(
            work,
            work.Call is ReservationCall.Commit
                ? PricingReservationState.CommitGivenUp
                : PricingReservationState.ReleaseGivenUp,
            ct);

    public Task FailAsync(ReservationWork work, CancellationToken ct) => ExecuteAsync(FailSql, Key(work), ct);

    // Every write is on the lease, so a pass that outlived its own moves nothing a later one holds.
    private static object Key(ReservationWork work) => new { work.OrderId, work.LockedUntil };

    private async Task<bool> MoveAsync(ReservationWork work, PricingReservationState state, CancellationToken ct) =>
        await ExecuteAsync(MoveSql, new { work.OrderId, work.LockedUntil, State = state.ToString() }, ct) == 1;

    private async Task<int> ExecuteAsync(string sql, object? parameters, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        return await connection.ExecuteAsync(new CommandDefinition(sql, parameters, cancellationToken: ct));
    }
}
