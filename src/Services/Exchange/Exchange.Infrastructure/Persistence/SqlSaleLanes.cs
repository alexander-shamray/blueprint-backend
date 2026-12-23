using System.Text.Json;
using Common.Application;
using Dapper;
using Exchange.Application.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Exchange.Infrastructure.Persistence;

/// <summary>The lanes as statements in the caller's transaction, each holding its location's row to the end of it
/// (ADR-370).</summary>
internal sealed class SqlSaleLanes(IUnitOfWork unit, ExchangeDbContext db) : ISaleLanes
{
    private const string OpenSql =
        """
        INSERT INTO exchange.SaleLanes (LocationId, Code, LastNumber, CountedThrough, Attempts, NextAttemptAt)
        SELECT @LocationId, @Code, 0, 0, 0, SYSDATETIMEOFFSET()
        WHERE NOT EXISTS (
            SELECT 1
            FROM exchange.SaleLanes WITH (UPDLOCK, HOLDLOCK)
            WHERE LocationId = @LocationId);
        """;

    // Past what the source has counted too: a database put back to an older day would else give a number again.
    private const string NumberSql =
        """
        UPDATE exchange.SaleLanes
        SET LastNumber = CASE WHEN CountedThrough > LastNumber THEN CountedThrough ELSE LastNumber END + 1
        OUTPUT inserted.LastNumber
        WHERE LocationId = @LocationId;
        """;

    private const string EndTurnSql =
        """
        UPDATE exchange.SaleLanes
        SET
            LockedUntil   = NULL,
            Attempts      = 0,
            FailingSince  = NULL,
            NextAttemptAt = SYSDATETIMEOFFSET()
        WHERE LocationId = @LocationId
            AND LockedUntil = @Lease;
        """;

    // The lane before its documents, as the unit that records an answer takes them.
    private const string CountedSql =
        """
        UPDATE exchange.SaleLanes
        SET CountedThrough = @Through
        WHERE LocationId = @LocationId;

        UPDATE d
        SET SettledAt = @Now
        FROM exchange.SaleDocuments d
            INNER JOIN OPENJSON(@Settled) WITH (DocumentId uniqueidentifier '$') s
                ON s.DocumentId = d.DocumentId;
        """;

    public async Task<long> NextNumberAsync(Guid locationId, string? code, CancellationToken ct)
    {
        if (code is not null)
            await OpenAsync(locationId, code, ct);

        (DbTransactionScope scope, object at) = (Scope(), new { LocationId = locationId });

        return await scope.Connection.QuerySingleAsync<long>(
            new CommandDefinition(NumberSql, at, scope.Transaction, cancellationToken: ct));
    }

    public async Task<bool> EndTurnAsync(Guid locationId, DateTimeOffset lease, CancellationToken ct)
    {
        DbTransactionScope scope = Scope();

        return await scope.Connection.ExecuteAsync(
            new CommandDefinition(
                EndTurnSql,
                new { LocationId = locationId, Lease = lease },
                scope.Transaction,
                cancellationToken: ct)) == 1;
    }

    public async Task CountedAsync(Guid locationId, SalesCounted counted, DateTimeOffset now, CancellationToken ct)
    {
        await OpenAsync(locationId, counted.Code, ct);
        await unit.ExecuteRawAsync(
            CountedSql,
            new
            {
                LocationId = locationId,
                counted.Through,
                Settled = JsonSerializer.Serialize(counted.Settled.Select(document => document.Value)),
                Now = now
            },
            ct);
    }

    private Task OpenAsync(Guid locationId, string code, CancellationToken ct) =>
        unit.ExecuteRawAsync(OpenSql, new { LocationId = locationId, Code = code }, ct);

    // IUnitOfWork's raw statement answers nothing, and these two are asked for what they did.
    private DbTransactionScope Scope() =>
        db.Database.CurrentTransaction is { } transaction
            ? new DbTransactionScope(db.Database.GetDbConnection(), transaction.GetDbTransaction())
            : throw new InvalidOperationException("A lane is held only inside the unit of work's transaction (§6.3).");

    private readonly record struct DbTransactionScope(
        System.Data.Common.DbConnection Connection,
        System.Data.Common.DbTransaction Transaction);
}
