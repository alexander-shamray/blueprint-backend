using System.Data;
using Common.Application;
using Common.Infrastructure.Switching;
using Dapper;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Receipts.Infrastructure.Retention;

/// <summary>ADR-053's window over an order's record and its receipts, which go together or not at all.</summary>
/// <remarks>Apart from <c>RetentionPurgeService</c>, whose windows are housekeeping (ADR-053).</remarks>
public sealed class ReceiptsRetentionService(
    IDbConnectionFactory connections,
    IOptions<ReceiptsJurisdictionOptions> windows,
    TimeProvider clock,
    ILogger<ReceiptsRetentionService> log,
    OperatorSwitches? switches = null) : SwitchedPollingWorker(switches)
{
    /// <summary>The name ADR-113's switches would read; this host registers none, so here nothing does.</summary>
    public const string Name = "receipts-retention";

    /// <summary>Slow on purpose: a window is measured in days, and a pass competes with the claims.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    /// <summary>Under SQL Server's 2,100-parameter ceiling, as the delete carries one parameter per key.</summary>
    public const int BatchSize = 500;

    /// <summary>Batches per pass, so a backlog drains and a pass still ends.</summary>
    public const int MaxBatchesPerPass = 20;

    // The window starts at the last of the order's events and its receipts' endings. A receipt still pending has no
    // ending, so what is owed is never deleted, however old: receipts.overdue is what reports it.
    private const string Expired =
        """
        o.LastEventAt < @Before
            AND NOT EXISTS (
                SELECT 1
                FROM receipts.Receipts r
                WHERE r.OrderId = o.OrderId
                    AND (r.EndedAt IS NULL OR r.EndedAt >= @Before))
        """;

    private const string ExpiredSql =
        $"""
        SELECT TOP (@BatchSize) o.OrderId
        FROM receipts.Orders o
        WHERE {Expired}
        ORDER BY o.LastEventAt;
        """;

    // Asked again, so an order an event reached since the select is kept. The order goes first, as its event's
    // handler locks it first; its lines, charges, captures and refunds go by the cascade.
    private const string DeleteOrdersSql =
        $"""
        DELETE o
        OUTPUT deleted.OrderId
        FROM receipts.Orders o
        WHERE o.OrderId IN @Orders
            AND {Expired};
        """;

    private const string DeleteReceiptsSql = "DELETE FROM receipts.Receipts WHERE OrderId IN @Orders;";

    private static readonly Action<ILogger, int, int, Exception?> Purged =
        LoggerMessage.Define<int, int>(
            LogLevel.Information,
            new EventId(1, nameof(Purged)),
            "Receipts retention deleted {Orders} order(s) and their {Receipts} receipt(s).");

    private static readonly Action<ILogger, Exception?> PurgeFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(2, nameof(PurgeFailed)),
            "Receipts retention failed; retrying next pass.");

    // Read once and so refused at start, beside ValidateOnStart (ADR-053).
    private readonly TimeSpan _window = windows.Value.ReceiptRetention!.Value;

    public override string SwitchName => Name;

    protected override TimeSpan PassInterval => Interval;

    // A pass at start, or a deployment restarting more often than Interval would never apply the window.
    protected override bool PassAtStart => true;

    protected override Task RunPassAsync(CancellationToken stoppingToken) => PurgeAsync(stoppingToken);

    protected override void OnPassFailed(Exception exception) => PurgeFailed(log, exception);

    /// <summary>One pass, public so tests drive it rather than race a timer (§12.4).</summary>
    public async Task<(int Orders, int Receipts)> PurgeAsync(CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();
        connection.Open();

        DateTimeOffset before = clock.GetUtcNow() - _window;
        int orders = 0;
        int receipts = 0;

        for (int batch = 0; batch < MaxBatchesPerPass; batch++)
        {
            Guid[] expired =
            [
                .. await connection.QueryAsync<Guid>(
                    new CommandDefinition(ExpiredSql, new { BatchSize, Before = before }, cancellationToken: ct))
            ];

            if (expired.Length == 0)
                break;

            (int gone, int theirs) = await DeleteAsync(connection, expired, before, ct);
            orders += gone;
            receipts += theirs;

            if (expired.Length < BatchSize)
                break;
        }

        Purged(log, orders, receipts, null);
        return (orders, receipts);
    }

    // One transaction, since no key ties a receipt to its order: a crash between the two would leave receipts that
    // no later pass looks for.
    private static async Task<(int Orders, int Receipts)> DeleteAsync(
        IDbConnection connection,
        Guid[] expired,
        DateTimeOffset before,
        CancellationToken ct)
    {
        using IDbTransaction transaction = connection.BeginTransaction();

        Guid[] gone =
        [
            .. await connection.QueryAsync<Guid>(
                new CommandDefinition(
                    DeleteOrdersSql,
                    new { Orders = expired, Before = before },
                    transaction,
                    cancellationToken: ct))
        ];
        int receipts = gone.Length == 0
            ? 0
            : await connection.ExecuteAsync(
                new CommandDefinition(DeleteReceiptsSql, new { Orders = gone }, transaction, cancellationToken: ct));

        transaction.Commit();
        return (gone.Length, receipts);
    }
}
