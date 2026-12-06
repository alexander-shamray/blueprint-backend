using System.Data;
using Common.Application;
using Common.Infrastructure.Switching;
using Dapper;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Payments.Infrastructure.Retention;

/// <summary>ADR-250's window over ADR-241's notification log, the worker's alone.</summary>
/// <remarks>
/// Apart from <c>RetentionPurgeService</c>, whose tables are every service's and whose windows are §9.5's. A row
/// that goes takes the memory of its event with it: a resend after that finds the intent already moved.
/// </remarks>
public sealed class PaymentsRetentionService : SwitchedPollingWorker
{
    /// <summary>The name an operator lists to switch the purge off (ADR-113, ADR-251).</summary>
    public const string Name = "payments-retention";

    /// <summary>Slow on purpose: the window is measured in days.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    /// <summary>Rows one statement deletes, so no delete holds its locks for long.</summary>
    public const int BatchSize = 500;

    /// <summary>Batches per pass, so a backlog drains and a pass still ends.</summary>
    public const int MaxBatchesPerPass = 20;

    /// <summary>Whether a pass that deleted <paramref name="rows"/> ended on its bound, not on an empty log.</summary>
    public static bool EndedOnItsBound(int rows) => rows >= BatchSize * MaxBatchesPerPass;

    // READPAST, so two replicas' passes take different rows rather than queue behind each other's locks.
    private const string DeleteExpired =
        """
        DELETE TOP (@BatchSize)
        FROM payments.PaymentNotifications WITH (READPAST, ROWLOCK)
        WHERE ReceivedAt < @Before;
        """;

    private static readonly Action<ILogger, int, Exception?> Purged =
        LoggerMessage.Define<int>(
            LogLevel.Information,
            new EventId(1, nameof(Purged)),
            "Payments retention deleted {Rows} row(s) from the notification log.");

    private static readonly Action<ILogger, Exception?> PurgeFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(2, nameof(PurgeFailed)),
            "Payments retention failed; retrying next pass.");

    private static readonly Action<ILogger, int, Exception?> Backlogged =
        LoggerMessage.Define<int>(
            LogLevel.Warning,
            new EventId(3, nameof(Backlogged)),
            "Payments retention ended a pass on its bound of {Rows} row(s); the next starts at once.");

    // Written by the timer's pass alone, never by PurgeAsync, which tests run side by side.
    private bool _passFilled;

    private readonly IDbConnectionFactory _connections;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _retention;
    private readonly ILogger<PaymentsRetentionService> _log;

    public PaymentsRetentionService(
        IDbConnectionFactory connections,
        TimeProvider clock,
        IOptions<NotificationLogOptions> options,
        ILogger<PaymentsRetentionService> log,
        OperatorSwitches? switches = null)
        : base(switches)
    {
        _connections = connections;
        _clock = clock;
        _retention = options.Value.Retention;
        _log = log;
    }

    public override string SwitchName => Name;

    protected override TimeSpan PassInterval => Interval;

    // A pass at start, or a deployment restarting more often than Interval would never apply the window.
    protected override bool PassAtStart => true;

    // A pass that ended on its bound left rows past the window, which an hour's wait would only add to.
    protected override bool PassFilled => _passFilled;

    protected override async Task RunPassAsync(CancellationToken stoppingToken)
    {
        _passFilled = false;

        int purged = await PurgeAsync(stoppingToken);

        _passFilled = EndedOnItsBound(purged);
        if (_passFilled)
            Backlogged(_log, purged, null);
    }

    protected override void OnPassFailed(Exception exception) => PurgeFailed(_log, exception);

    /// <summary>One pass, public so tests drive it rather than race a timer (§12.4); the rows it deleted.</summary>
    public async Task<int> PurgeAsync(CancellationToken ct)
    {
        using IDbConnection connection = _connections.Create();

        // The registered clock rather than DateTimeOffset.UtcNow, for §9.5's reason: a test host substitutes it.
        DateTimeOffset before = _clock.GetUtcNow() - _retention;
        int total = 0;

        for (int batch = 0; batch < MaxBatchesPerPass; batch++)
        {
            int deleted = await connection.ExecuteAsync(
                new CommandDefinition(DeleteExpired, new { BatchSize, Before = before }, cancellationToken: ct));

            total += deleted;
            if (deleted < BatchSize)
                break;
        }

        Purged(_log, total, null);
        return total;
    }
}
