using System.Data;
using Common.Application;
using Dapper;
using Microsoft.Extensions.Options;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Infrastructure.Reconciliation;

/// <summary>One intent a pass holds the lease of, as the claim read it.</summary>
internal sealed record ReconciliationWork(
    Guid OrderId,
    int Sequence,
    string Status,
    string Channel,
    string? Reference,
    decimal Amount,
    string Currency,
    DateTimeOffset CreatedAt,
    int CheckAttempts,
    string? TraceParent,
    string? TraceState,
    DateTimeOffset LockedUntil,
    Guid RefundIdKey,
    DateTimeOffset NextCheckAt,
    string? EndedReason)
{
    public PaymentIntentId Payment => new(new OrderId(OrderId), Sequence);
}

/// <summary>ADR-252's lease over the intents a check is owed for, in <c>FulfilmentClaims</c>' shape.</summary>
/// <remarks>On <see cref="TimeProvider"/>'s clock, as <c>NextCheckAt</c> is written, so a suite holds both.</remarks>
internal sealed class ReconciliationClaims(IDbConnectionFactory connections, IOptions<ReconciliationOptions> options)
{
    // One statement selects and leases, so two replicas cannot take one row; READPAST skips another's. By status
    // too: a pod of the release before settles an intent and leaves its check standing. ADR-258: money that was
    // taken is asked about only while a refund of it is accepted, which IX_Refunds_OrderId answers.
    private const string ClaimSql =
        """
        WITH claimable AS (
            SELECT TOP (@BatchSize) i.*
            FROM payments.PaymentIntents i WITH (UPDLOCK, READPAST, ROWLOCK)
            WHERE i.NextCheckAt <= @Now
                AND (
                    i.Status IN ('Pending', 'Cancelled')
                    OR (
                        i.Status IN ('Captured', 'Unreturned')
                        AND EXISTS (
                            SELECT 1
                            FROM payments.Refunds r
                            WHERE r.OrderId = i.OrderId
                                AND r.Sequence = i.Sequence
                                AND r.Status = 'Accepted')))
                AND i.CreatedAt <= @OpenedBy
                AND (i.LockedUntil IS NULL OR i.LockedUntil < @Now)
            ORDER BY i.NextCheckAt
        )
        UPDATE claimable
        SET LockedUntil = DATEADD(second, @LeaseSeconds, @Now)
        OUTPUT inserted.OrderId, inserted.Sequence, inserted.Status, inserted.Channel, inserted.Reference,
            inserted.Amount, inserted.Currency, inserted.CreatedAt, inserted.CheckAttempts, inserted.TraceParent,
            inserted.TraceState, inserted.LockedUntil, inserted.RefundIdKey, inserted.NextCheckAt,
            inserted.DeclineReason AS EndedReason;
        """;

    // Only while the lease is still this pass's. A row whose check is no longer owed keeps none, and one made due
    // under the lease keeps that time, unless @Claimed is null: the pass answered what made it due, or faulted on it.
    private const string ReleaseSql =
        """
        UPDATE payments.PaymentIntents
        SET
            CheckAttempts = CheckAttempts + 1,
            LockedUntil   = NULL,
            NextCheckAt   = CASE
                WHEN NextCheckAt IS NULL OR NextCheckAt <> @Claimed THEN NextCheckAt
                ELSE @Next
            END
        WHERE OrderId = @OrderId
            AND Sequence = @Sequence
            AND LockedUntil = @Lease;
        """;

    public async Task<IReadOnlyList<ReconciliationWork>> ClaimAsync(DateTimeOffset now, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        ReconciliationOptions pace = options.Value;

        // CommandDefinition, so a shutdown's token can interrupt a blocked claim.
        return
        [
            .. await connection.QueryAsync<ReconciliationWork>(
                new CommandDefinition(
                    ClaimSql,
                    new
                    {
                        BatchSize = pace.ClaimBatchSize,
                        pace.LeaseSeconds,
                        Now = now,
                        OpenedBy = now - pace.PendingAge
                    },
                    cancellationToken: ct))
        ];
    }

    public async Task ReleaseAsync(
        PaymentIntentId payment,
        DateTimeOffset lease,
        DateTimeOffset? claimed,
        DateTimeOffset next,
        CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        await connection.ExecuteAsync(
            new CommandDefinition(
                ReleaseSql,
                new
                {
                    OrderId = payment.Order.Value,
                    payment.Sequence,
                    Lease = lease,
                    Claimed = claimed,
                    Next = next
                },
                cancellationToken: ct));
    }
}
