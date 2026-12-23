using System.Data;
using Common.Application;
using Dapper;

namespace Exchange.Infrastructure.Export;

/// <summary>A location's turn to send, held by one host until <paramref name="LockedUntil"/>.</summary>
internal sealed record SaleTurn(Guid LocationId, string Code, DateTimeOffset LockedUntil);

/// <summary>Whose turn it is, and the backoff of a location whose send failed (ADR-370).</summary>
/// <remarks>The database's clock alone, as <see cref="Persistence.ImportLease"/>'s is.</remarks>
internal sealed class SaleTurns(IDbConnectionFactory connections)
{
    /// <summary>How many locations send at once, each over its own connection to the one connector.</summary>
    internal const int BatchSize = 4;

    /// <summary>Longer than the two calls a turn makes, each at its whole budget.</summary>
    internal const int LeaseSeconds = 120;

    /// <summary>The wait after a first failure, doubled for each one after it.</summary>
    internal const int BackoffBaseSeconds = 5;

    /// <summary>The doublings, so that a source that is back is found out within minutes.</summary>
    internal const int BackoffAttemptCap = 6;

    private static readonly string ClaimSql =
        $"""
        WITH claimable AS (
            SELECT TOP ({BatchSize}) l.*
            FROM exchange.SaleLanes l WITH (UPDLOCK, READPAST, ROWLOCK)
            WHERE l.NextAttemptAt <= SYSDATETIMEOFFSET()
                AND (l.LockedUntil IS NULL OR l.LockedUntil < SYSDATETIMEOFFSET())
                AND (
                    EXISTS (
                        SELECT 1
                        FROM exchange.SaleDocuments d
                        WHERE d.LocationId = l.LocationId
                            AND d.State = N'Queued')
                    OR EXISTS (
                        SELECT 1
                        FROM exchange.SaleDocuments d
                        WHERE d.LocationId = l.LocationId
                            AND d.NextStatus IS NOT NULL))
            ORDER BY l.NextAttemptAt
        )
        UPDATE claimable
        SET LockedUntil = DATEADD(second, {LeaseSeconds}, SYSDATETIMEOFFSET())
        OUTPUT inserted.LocationId, inserted.Code, inserted.LockedUntil;
        """;

    // On the lease, so a pass that outlived its own moves nothing a later one holds.
    private static readonly string BackOffSql =
        $"""
        UPDATE exchange.SaleLanes
        SET
            Attempts      = Attempts + 1,
            LockedUntil   = NULL,
            FailingSince  = COALESCE(FailingSince, SYSDATETIMEOFFSET()),
            NextAttemptAt = DATEADD(
                second,
                POWER(2, CASE WHEN Attempts > {BackoffAttemptCap}
                              THEN {BackoffAttemptCap}
                              ELSE Attempts END) * {BackoffBaseSeconds},
                SYSDATETIMEOFFSET())
        WHERE LocationId = @LocationId
            AND LockedUntil = @LockedUntil;
        """;

    private const string ReleaseSql =
        """
        UPDATE exchange.SaleLanes
        SET LockedUntil = NULL
        WHERE LocationId = @LocationId
            AND LockedUntil = @LockedUntil;
        """;

    public async Task<IReadOnlyList<SaleTurn>> ClaimAsync(CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        return [.. await connection.QueryAsync<SaleTurn>(new CommandDefinition(ClaimSql, cancellationToken: ct))];
    }

    public Task BackOffAsync(SaleTurn turn, CancellationToken ct) => EndAsync(BackOffSql, turn, ct);

    /// <summary>Gives back a turn that had nothing to send, which is no failure.</summary>
    public Task ReleaseAsync(SaleTurn turn, CancellationToken ct) => EndAsync(ReleaseSql, turn, ct);

    private async Task EndAsync(string sql, SaleTurn turn, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        await connection.ExecuteAsync(
            new CommandDefinition(sql, new { turn.LocationId, turn.LockedUntil }, cancellationToken: ct));
    }
}
