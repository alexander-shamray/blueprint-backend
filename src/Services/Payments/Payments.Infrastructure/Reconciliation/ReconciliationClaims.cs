using System.Data;
using Common.Application;
using Dapper;
using Microsoft.Extensions.Options;

namespace Payments.Infrastructure.Reconciliation;

/// <summary>One intent a pass holds the lease of, as the claim read it.</summary>
internal sealed record ReconciliationWork(
    Guid OrderId,
    string Status,
    string Channel,
    string? Reference,
    decimal Amount,
    string Currency,
    DateTimeOffset CreatedAt,
    int CheckAttempts,
    DateTimeOffset LockedUntil);

/// <summary>ADR-252's lease over the intents a check is owed for, in <c>FulfilmentClaims</c>' shape.</summary>
/// <remarks>On <see cref="TimeProvider"/>'s clock, as <c>NextCheckAt</c> is written, so a suite holds both.</remarks>
internal sealed class ReconciliationClaims(IDbConnectionFactory connections, IOptions<ReconciliationOptions> options)
{
    // One statement selects and leases, so two replicas cannot take one row; READPAST skips another's. By status
    // too: a pod of the release before settles an intent and leaves its check standing.
    private const string ClaimSql =
        """
        WITH claimable AS (
            SELECT TOP (@BatchSize) *
            FROM payments.PaymentIntents WITH (UPDLOCK, READPAST, ROWLOCK)
            WHERE NextCheckAt <= @Now
                AND (Status = 'Pending' OR (Status = 'Cancelled' AND Reference IS NOT NULL))
                AND CreatedAt <= @OpenedBy
                AND (LockedUntil IS NULL OR LockedUntil < @Now)
            ORDER BY NextCheckAt
        )
        UPDATE claimable
        SET LockedUntil = DATEADD(second, @LeaseSeconds, @Now)
        OUTPUT inserted.OrderId, inserted.Status, inserted.Channel, inserted.Reference, inserted.Amount,
            inserted.Currency, inserted.CreatedAt, inserted.CheckAttempts, inserted.LockedUntil;
        """;

    // Only while the lease is still this pass's. A row whose check is no longer owed keeps none.
    private const string ReleaseSql =
        """
        UPDATE payments.PaymentIntents
        SET
            CheckAttempts = CheckAttempts + 1,
            LockedUntil   = NULL,
            NextCheckAt   = CASE WHEN NextCheckAt IS NULL THEN NULL ELSE @Next END
        WHERE OrderId = @OrderId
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

    public async Task ReleaseAsync(Guid orderId, DateTimeOffset lease, DateTimeOffset next, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        await connection.ExecuteAsync(
            new CommandDefinition(
                ReleaseSql,
                new { OrderId = orderId, Lease = lease, Next = next },
                cancellationToken: ct));
    }
}
