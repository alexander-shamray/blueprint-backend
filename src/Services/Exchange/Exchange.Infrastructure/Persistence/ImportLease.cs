using System.Data;
using Common.Application;
using Dapper;
using Exchange.Application.Flows;
using Microsoft.EntityFrameworkCore;

namespace Exchange.Infrastructure.Persistence;

/// <summary>The lease one cycle at a time holds, renewed before each page (ADR-368).</summary>
/// <remarks>The database's clock alone, as §9.4's lease is, so two hosts' own never disagree about who holds it.
/// </remarks>
internal sealed class ImportLease(IDbConnectionFactory connections, ExchangeDbContext db) : IImportLease
{
    /// <summary>Longer than a page's budget and the request a cancelled one may leave running at a neighbour.</summary>
    internal const int LeaseSeconds = 180;

    private static readonly string TakeSql =
        $"""
        UPDATE exchange.ImportLeases
        SET
            Holder      = @Holder,
            LockedUntil = DATEADD(second, {LeaseSeconds}, SYSDATETIMEOFFSET())
        WHERE Id = 1
            AND (Holder = @Holder OR LockedUntil <= SYSDATETIMEOFFSET());

        IF @@ROWCOUNT = 0
            INSERT INTO exchange.ImportLeases (Id, Holder, LockedUntil)
            SELECT 1, @Holder, DATEADD(second, {LeaseSeconds}, SYSDATETIMEOFFSET())
            WHERE NOT EXISTS (
                SELECT 1
                FROM exchange.ImportLeases WITH (UPDLOCK, HOLDLOCK)
                WHERE Id = 1);

        SELECT COUNT(*)
        FROM exchange.ImportLeases
        WHERE Id = 1
            AND Holder = @Holder;
        """;

    private const string ReleaseSql =
        """
        UPDATE exchange.ImportLeases
        SET LockedUntil = SYSDATETIMEOFFSET()
        WHERE Id = 1
            AND Holder = @Holder;
        """;

    /// <summary>Takes the lease where it is free, and renews it where <paramref name="holder"/> has it.</summary>
    public async Task<bool> TakeAsync(Guid holder, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        return await connection.ExecuteScalarAsync<int>(
            new CommandDefinition(TakeSql, new { Holder = holder }, cancellationToken: ct)) == 1;
    }

    public async Task ReleaseAsync(Guid holder, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        await connection.ExecuteAsync(
            new CommandDefinition(ReleaseSql, new { Holder = holder }, cancellationToken: ct));
    }

    // An update that changes nothing, for the lock: the lease cannot be taken over before this page is written.
    public async Task<bool> HoldAsync(Guid holder, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE exchange.ImportLeases
            SET Holder = Holder
            WHERE Id = 1
                AND Holder = {holder}
                AND LockedUntil > SYSDATETIMEOFFSET()
            """,
            ct) == 1;
}
