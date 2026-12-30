using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Text.Json;
using Common.Application;
using Common.Contracts;
using Common.Domain;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Switching;
using Common.Infrastructure.Tracing;
using Dapper;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Common.Infrastructure.Outbox;

/// <summary>§9.4's dispatcher: an atomic claim that leases a batch, then delivery that fails per row.</summary>
public sealed class OutboxDispatcher : SwitchedPollingWorker
{
    /// <summary>The name an operator lists to switch the dispatcher off (ADR-113).</summary>
    public const string Name = "outbox-dispatcher";

    /// <summary>§9.4's attempt cap, which §13.6's abandoned-rows gauge reads; public for the suites.</summary>
    public const int MaxAttempts = 10;

    /// <summary>How many rows one claim leases, public so §13.6's runbook sizes this number, not a copy.</summary>
    public const int ClaimBatchSize = 100;

    /// <summary>How many Broker rows a pass publishes at once (ADR-163).</summary>
    public const int BrokerConcurrency = 8;

    /// <summary>How many commands' Local rows a pass projects at once, each command's in turn (ADR-181).</summary>
    public const int LocalConcurrency = 4;

    /// <summary>A claim's lease: longer than a slow batch, short enough for a killed replica.</summary>
    public const int LeaseSeconds = 60;

    /// <summary>The backoff after a failure with <c>n</c> attempts before it: <c>2^min(n, BackoffAttemptCap) ×
    /// BackoffBaseSeconds</c> seconds.</summary>
    /// <remarks>The cap keeps <see cref="MaxAttempts"/> near enough for §13.6's alert to act on.</remarks>
    public const int BackoffBaseSeconds = 5;

    /// <inheritdoc cref="BackoffBaseSeconds"/>
    public const int BackoffAttemptCap = 8;

    /// <summary>How long the timer's passes leave Broker rows unclaimed, and a handed-back row stays leased, once
    /// the broker held a send past <see cref="BrokerDeadline.Limit"/>.</summary>
    /// <remarks>Short enough that a probe and its deadline stay inside §13.6's Local threshold.</remarks>
    public const int BrokerPauseSeconds = 15;

    /// <summary>The tick a pass falls back on when no commit of this process wakes one (ADR-228), which §13.7's
    /// <c>projection.lag</c> target leaves room for.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>The source of each row's delivery span, which §13.2's tracing registers by this name.</summary>
    public const string ActivitySourceName = "Commerce.Outbox";

    private static readonly ActivitySource Deliveries = new(ActivitySourceName);

    // Compiled once, for CA1848 (ADR-019): this loop runs every PollInterval.
    private static readonly Action<ILogger, Exception?> ClaimFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(1, nameof(ClaimFailed)),
            "Outbox claim failed; retrying next tick.");

    private static readonly Action<ILogger, Guid, string, int, int, Exception?> DeliveryFailed =
        LoggerMessage.Define<Guid, string, int, int>(
            LogLevel.Error,
            new EventId(2, nameof(DeliveryFailed)),
            "Outbox message {MessageId} on lane {Lane} failed, attempt {Attempt} of {Max}.");

    private static readonly Action<ILogger, string, Exception?> BookkeepingFailed =
        LoggerMessage.Define<string>(
            LogLevel.Error,
            new EventId(3, nameof(BookkeepingFailed)),
            "Outbox {Statement} statement failed; its rows stay leased until the lease ends and are claimed again.");

    private static readonly Action<ILogger, double, int, int, Exception?> PublishBlocked =
        LoggerMessage.Define<double, int, int>(
            LogLevel.Error,
            new EventId(4, nameof(PublishBlocked)),
            "Outbox publish blocked: the broker took no message in {Limit} s; {Rows} rows handed back uncharged and " +
            "Broker rows paused for {Pause} s.");

    private readonly IServiceScopeFactory _scopes;
    private readonly MessagingMetrics _metrics;
    private readonly TimeProvider _clock;
    private readonly OutboxSignal _signal;
    private readonly ILogger<OutboxDispatcher> _log;

    // Composed once from the registered table, which is why these are fields, not consts.
    private readonly string _claimSql;
    private readonly string _claimLocalSql;
    private readonly string _completeSql;
    private readonly string _failSql;
    private readonly string _handBackSql;

    // Written by the timer's pass alone, never by ProcessBatchAsync, which tests run side by side.
    private bool _passFilled;
    private bool _passStalled;
    private long? _blockedAt;

    public OutboxDispatcher(
        IServiceScopeFactory scopes,
        OutboxTable table,
        MessagingMetrics metrics,
        TimeProvider clock,
        ILogger<OutboxDispatcher> log,
        OutboxSignal signal,
        OperatorSwitches? switches = null)
        : base(switches)
    {
        _scopes = scopes;
        _metrics = metrics;
        _clock = clock;
        _log = log;
        _signal = signal;

        string buckets = string.Join(", ", Enumerable.Range(0, OutboxMessage.ClaimBuckets).Select(b => $"({b})"));

        // Selects, leases and counts the attempt in one statement, so two replicas cannot take the same row and a
        // row whose fail statement never ran still nears the cap (ADR-211). Each bucket offers its oldest rows and
        // the claim keeps the oldest of those, so the batch is the table's oldest (ADR-180).
        string ClaimOf(string lanes) =>
            $"""
            WITH claimable AS (
                SELECT TOP ({ClaimBatchSize}) oldest.Id
                FROM (VALUES {buckets}) AS bucket (Number)
                CROSS APPLY (
                    SELECT TOP ({ClaimBatchSize}) candidate.Id, candidate.OccurredAt
                    FROM {table.QualifiedName} AS candidate WITH (UPDLOCK, READPAST, ROWLOCK)
                    WHERE candidate.{OutboxMessage.ClaimBucketColumn} = bucket.Number
                        AND candidate.ProcessedAt IS NULL
                        AND candidate.Attempts < @MaxAttempts
                        AND (candidate.LockedUntil IS NULL OR candidate.LockedUntil < SYSDATETIMEOFFSET()){lanes}
                    ORDER BY candidate.OccurredAt
                ) AS oldest
                ORDER BY oldest.OccurredAt
            )
            UPDATE outbox
            SET
                LockedUntil = DATEADD(second, {LeaseSeconds}, SYSDATETIMEOFFSET()),
                Attempts    = outbox.Attempts + 1
            OUTPUT
                inserted.Id,
                inserted.MessageId,
                inserted.CorrelationId,
                inserted.MessageType,
                inserted.Payload,
                inserted.Lane,
                inserted.Attempts,
                inserted.OccurredAt,
                inserted.TraceParent,
                inserted.TraceState,
                inserted.LockedUntil AS Lease
            FROM {table.QualifiedName} AS outbox
            INNER JOIN claimable
                ON claimable.Id = outbox.Id;
            """;

        _claimSql = ClaimOf("");

        // While the broker blocks, so its backlog cannot fill the claim ahead of the Local rows (§9.4).
        _claimLocalSql = ClaimOf($" AND candidate.Lane <> '{nameof(OutboxLane.Broker)}'");

        // One statement per pass, since each commit takes a latch and a log flush (ADR-161).
        _completeSql =
            $"""
            UPDATE outbox
            SET ProcessedAt = SYSDATETIMEOFFSET(), LockedUntil = NULL
            FROM {table.QualifiedName} AS outbox
            INNER JOIN OPENJSON(@Ids) WITH (Id BIGINT '$') AS delivered
                ON delivered.Id = outbox.Id;
            """;

        // Backs off by pushing the lease forward, on the attempts before the one the claim counted (ADR-211). At the
        // cap the lease is cleared instead, since §13.6's abandoned count skips a leased row as maybe still tried.
        // Only while the lease is still this pass's: a lapsed pass would overwrite a reclaimer's lease (ADR-217).
        _failSql =
            $"""
            UPDATE {table.QualifiedName}
            SET
                LastError   = LEFT(@Error, {OutboxMessage.LastErrorMaxLength}),
                LockedUntil = CASE
                    WHEN Attempts >= {MaxAttempts} THEN NULL
                    ELSE DATEADD(
                        second,
                        POWER(2, CASE WHEN Attempts - 1 > {BackoffAttemptCap}
                                      THEN {BackoffAttemptCap}
                                      ELSE Attempts - 1 END) * {BackoffBaseSeconds},
                        SYSDATETIMEOFFSET())
                END
            WHERE Id = @Id
                AND LockedUntil = @Lease;
            """;

        // Takes back the attempt the claim counted, as a blocked broker says nothing about the row, and would bring
        // every row to the cap in one long block; under this pass's lease only, as the fail statement is (ADR-217).
        _handBackSql =
            $"""
            UPDATE outbox
            SET
                Attempts    = outbox.Attempts - 1,
                LastError   = LEFT(@Error, {OutboxMessage.LastErrorMaxLength}),
                LockedUntil = DATEADD(second, {BrokerPauseSeconds}, SYSDATETIMEOFFSET())
            FROM {table.QualifiedName} AS outbox
            INNER JOIN OPENJSON(@Ids) WITH (Id BIGINT '$') AS held
                ON held.Id = outbox.Id
            WHERE outbox.LockedUntil = @Lease;
            """;
    }

    public override string SwitchName => Name;

    protected override TimeSpan PassInterval => PollInterval;

    protected override bool PassFilled => _passFilled;

    protected override IPassWake Wake => _signal;

    protected override bool PassStalled => _passStalled;

    protected override TimeProvider TimerClock => _clock;

    protected override async Task RunPassAsync(CancellationToken stoppingToken)
    {
        _passFilled = false;
        _passStalled = false;

        bool paused = _blockedAt is long at && _clock.GetElapsedTime(at).TotalSeconds < BrokerPauseSeconds;

        (int claimed, int delivered, bool blocked) = await PassAsync(paused, stoppingToken);

        // Not renewed by a paused pass, which sends nothing and so learns nothing of the broker.
        if (!paused)
            _blockedAt = blocked ? _clock.GetTimestamp() : null;

        // A full claim says more rows wait; one that delivered nothing waits the poll out as its backoff (ADR-163).
        _passFilled = claimed == ClaimBatchSize && delivered > 0;

        // Rows claimed and none delivered is a failing lane, which closes the wake until the tick as its backoff
        // (ADR-163); an empty claim found nothing to fail on and leaves it open (ADR-228).
        _passStalled = claimed > 0 && delivered == 0;
    }

    protected override void OnPassFailed(Exception exception) => ClaimFailed(_log, exception);

    /// <summary>One claim-and-deliver pass, public so tests drive it rather than race a timer (§12.4).</summary>
    public async Task<int> ProcessBatchAsync(CancellationToken ct) =>
        (await PassAsync(paused: false, ct)).Delivered;

    private async Task<(int Claimed, int Delivered, bool Blocked)> PassAsync(bool paused, CancellationToken ct)
    {
        // The claim's scope holds only the connection, which outlives the per-row delivery scopes.
        await using AsyncServiceScope claimScope = _scopes.CreateAsyncScope();

        using IDbConnection connection =
            claimScope.ServiceProvider.GetRequiredService<IDbConnectionFactory>().Create();

        // CommandDefinition, so a shutdown's token reaches a blocked claim.
        List<OutboxClaim> claimed =
        [
            .. await connection.QueryAsync<OutboxClaim>(
                new CommandDefinition(
                    paused ? _claimLocalSql : _claimSql,
                    new { MaxAttempts },
                    cancellationToken: ct))
        ];

        // The rows share the claim's connection, which runs one command at a time, so their fail statements queue.
        using SemaphoreSlim writes = new(1, 1);
        Pass pass = new(connection, writes, new BrokerBlock(paused));
        BrokerDeadline.Watch(pass.Block);

        try
        {
            await DeliverAllAsync(pass, claimed, ct);
        }
        finally
        {
            // Under no token, so a stopped pass still completes the rows it delivered (ADR-161).
            if (!pass.Delivered.IsEmpty)
            {
                await WriteAsync(
                    connection,
                    "complete",
                    _completeSql,
                    new { Ids = JsonSerializer.Serialize(pass.Delivered) });
            }

            if (!pass.HandedBack.IsEmpty)
                await HandBackAsync(pass, claimed[0].Lease, paused);
        }

        return (claimed.Count, pass.Delivered.Count, pass.Block.Raised);
    }

    private async Task HandBackAsync(Pass pass, DateTimeOffset lease, bool paused)
    {
        // A paused pass hands back the Local rows that send; the pass that met the block has said so.
        if (!paused)
        {
            PublishBlocked(
                _log,
                BrokerDeadline.Limit.TotalSeconds,
                pass.HandedBack.Count,
                BrokerPauseSeconds,
                pass.Blocked);
        }

        // One lease for all, as one claim statement reads the engine's clock once.
        await WriteAsync(
            pass.Connection,
            "hand-back",
            _handBackSql,
            new
            {
                Ids = JsonSerializer.Serialize(pass.HandedBack),
                Lease = lease,
                Error = pass.Blocked?.ToString() ?? ""
            });
    }

    /// <summary>One of the pass's closing writes, caught so that it is never reported as a failed claim, nor
    /// replaces a delivery's exception.</summary>
    private async Task WriteAsync(IDbConnection connection, string statement, string sql, object parameters)
    {
        try
        {
            await connection.ExecuteAsync(
                new CommandDefinition(sql, parameters, cancellationToken: CancellationToken.None));
        }
        catch (Exception write)
        {
            BookkeepingFailed(_log, statement, write);
        }
    }

    private async Task DeliverAllAsync(Pass pass, List<OutboxClaim> claimed, CancellationToken ct)
    {
        ParallelOptions broker = new() { MaxDegreeOfParallelism = BrokerConcurrency, CancellationToken = ct };
        // No token here: with one, a stop after the last command's last row would throw though every row was
        // delivered; each row's own delivery still stops on the token (ADR-181).
        ParallelOptions local = new() { MaxDegreeOfParallelism = LocalConcurrency };

        // A publish is a round trip that waits on nothing else, so Broker rows overlap (ADR-163). Local rows overlap
        // across commands; one command's rows tend to write one read row, so they take turns, not contend (ADR-181).
        await Task.WhenAll(
            Parallel.ForEachAsync(
                claimed.Where(IsBroker),
                broker,
                async (message, _) => await DeliverOneAsync(pass, message, ct)),
            Parallel.ForEachAsync(
                claimed.Where(m => !IsBroker(m)).GroupBy(m => m.CorrelationId),
                local,
                async (command, _) => await DeliverSeriallyAsync(pass, [.. command], ct)));
    }

    private static bool IsBroker(OutboxClaim message) => message.Lane == nameof(OutboxLane.Broker);

    private async Task DeliverSeriallyAsync(Pass pass, List<OutboxClaim> rows, CancellationToken ct)
    {
        foreach (OutboxClaim message in rows)
            await DeliverOneAsync(pass, message, ct);
    }

    private async Task DeliverOneAsync(Pass pass, OutboxClaim message, CancellationToken ct)
    {
        // Not tried once the pass knows the broker is blocked, or every eight rows would wait out a deadline.
        if (pass.Block.Raised && IsBroker(message))
        {
            pass.HandedBack.Enqueue(message.Id);
            return;
        }

        // A child of the trace that staged the row, so MassTransit's publish, and the consumer it propagates to,
        // join that trace rather than starting one here (§9.4). A row with no context starts its own.
        ActivityContext staging = new StagedTrace(message.TraceParent, message.TraceState).ToParent();
        using Activity? span = Deliveries.StartActivity("outbox deliver", ActivityKind.Internal, staging);
        span?.SetTag("messaging.message.id", message.MessageId);

        // The column is unvalidated, so a lane outside the enum is one bounded tag value, never a new series (§13.3).
        string lane = IsBroker(message) || message.Lane == nameof(OutboxLane.Local) ? message.Lane : "unknown";
        long start = _clock.GetTimestamp();

        try
        {
            // A scope per row, so a handler that throws cannot hand the next row its half-mutated state.
            await using AsyncServiceScope delivery = _scopes.CreateAsyncScope();

            await DeliverAsync(delivery.ServiceProvider, message, _clock, ct);
            pass.Delivered.Enqueue(message.Id);
            _metrics.OutboxDelivered(lane, "delivered", _clock.GetElapsedTime(start));
        }
        catch (BrokerBlockedException ex)
        {
            span?.SetStatus(ActivityStatusCode.Error);
            _metrics.OutboxDelivered(lane, "failed", _clock.GetElapsedTime(start));

            // Logged once for the pass, not here for each row, and never as an attempt, which it does not cost.
            pass.Blocked ??= ex;
            pass.HandedBack.Enqueue(message.Id);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            span?.SetStatus(ActivityStatusCode.Error);

            // Timed before the fail statement, whose wait is the claim connection's queue, not this row's delivery.
            _metrics.OutboxDelivered(lane, "failed", _clock.GetElapsedTime(start));

            // Logged first, so a fail statement that throws cannot lose the delivery's own exception.
            DeliveryFailed(_log, message.MessageId, message.Lane, message.Attempts, MaxAttempts, ex);

            // One bad message does not affect the rest; the token, not the type, decides a stop (§9.4).
            await pass.Writes.WaitAsync(ct);

            try
            {
                await pass.Connection.ExecuteAsync(
                    new CommandDefinition(
                        _failSql,
                        new { message.Id, message.Lease, Error = ex.ToString() },
                        cancellationToken: ct));
            }
            catch (Exception write) when (!ct.IsCancellationRequested)
            {
                BookkeepingFailed(_log, "fail", write);
            }
            finally
            {
                pass.Writes.Release();
            }
        }
    }

    private static async Task DeliverAsync(
        IServiceProvider sp,
        OutboxClaim message,
        TimeProvider clock,
        CancellationToken ct)
    {
        // Through the map, not Type.GetType, so a name survives an assembly version bump (§9.4).
        Type type = sp.GetRequiredService<MessageTypeMap>().Resolve(message.MessageType);

        // The registered options Stage wrote through, converters included (§9.4).
        object payload = JsonSerializer.Deserialize(
            message.Payload,
            type,
            sp.GetRequiredService<OutboxJson>().Options)!;

        if (message.Lane == nameof(OutboxLane.Broker))
        {
            // Checked again: the row's lane and type were never validated by this process (§5.5).
            if (payload is not IIntegrationEvent)
            {
                throw new InvalidOperationException(
                    $"Outbox row {message.MessageId} is on the Broker lane carrying " +
                    $"{type.Name}, which is not an {nameof(IIntegrationEvent)}. Publishing it " +
                    "would put a domain event on the bus (§5.5).");
            }

            // A service on another transport registers its own publisher.
            if (sp.GetService<IBrokerPublisher>() is { } publisher)
            {
                await BrokerDeadline.SendAsync(
                    token => publisher.PublishAsync(payload, type, message.MessageId, message.CorrelationId, token),
                    clock,
                    ct);
                return;
            }

            IPublishEndpoint bus = sp.GetRequiredService<IPublishEndpoint>();

            await BrokerDeadline.SendAsync(
                token => bus.Publish(
                    payload,
                    type,
                    c =>
                    {
                        c.MessageId = message.MessageId;
                        c.CorrelationId = message.CorrelationId;
                    },
                    token),
                clock,
                ct);
            return;
        }

        if (message.Lane != nameof(OutboxLane.Local))
        {
            throw new InvalidOperationException(
                $"Outbox row {message.MessageId} carries lane '{message.Lane}', which is neither " +
                "Broker nor Local. The row is left for the §13.6 abandoned-row alert rather than " +
                "guessed at.");
        }

        // Local lane: projections outside the write transaction (§7.5), timed from the row's OccurredAt (§13.3).
        // The Broker guard's mirror: an unconstrained invoker would project anything the row carries.
        if (payload is not IDomainEvent)
        {
            throw new InvalidOperationException(
                $"Outbox row {message.MessageId} is on the Local lane carrying {type.Name}, " +
                $"which is not an {nameof(IDomainEvent)}. Projections run on domain events " +
                "(§7.5).");
        }

        await ProjectionInvoker.InvokeAllAsync(sp, payload, type, message.OccurredAt, ct);
    }

    /// <summary>What one pass's rows share while they are delivered side by side.</summary>
    private sealed class Pass(IDbConnection connection, SemaphoreSlim writes, BrokerBlock block)
    {
        private volatile BrokerBlockedException? _blocked;

        public IDbConnection Connection => connection;

        public SemaphoreSlim Writes => writes;

        public BrokerBlock Block => block;

        public ConcurrentQueue<long> Delivered { get; } = new();

        public ConcurrentQueue<long> HandedBack { get; } = new();

        /// <summary>The send that met the deadline, for the log line and the rows' <c>LastError</c>.</summary>
        public BrokerBlockedException? Blocked
        {
            get => _blocked;
            set => _blocked = value;
        }
    }
}
