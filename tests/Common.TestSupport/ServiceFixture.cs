using System.Data.Common;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Common.Application;
using Common.Infrastructure.Idempotency;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using MassTransit;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Respawn;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;
using Xunit;

namespace Common.TestSupport;

/// <summary>A real SQL Server migrated by the real migrator, a real broker and, where asked, Redis (§12.4).</summary>
/// <remarks>
/// Each service's <c>ServiceFixture</c> derives from this and keeps its names, migrator and stubs (ADR-056). The
/// two §7.1 identities share the container's <c>sa</c> login but keep separate keys.
/// </remarks>
public abstract class ServiceFixture<TFactory, TEntryPoint, TDbContext> : IAsyncLifetime
    where TFactory : WebApplicationFactory<TEntryPoint>
    where TEntryPoint : class
    where TDbContext : DbContext
{
    /// <summary>SQL Server's deadlock-victim error, one face of the race <see cref="ResetAsync"/> retries.</summary>
    private const int DeadlockVictim = 1205;

    /// <summary>A delete a reference refuses, the other: a row committed behind the delete of its own table.</summary>
    private const int ReferenceConflict = 547;

    /// <summary>Attempts, not retries.</summary>
    private const int ResetAttempts = 3;

    private static readonly TimeSpan BrokerCallBudget = BrokerManagement.CallBudget;

    /// <summary>How long a started host is given to bind its endpoints, generous for a loaded runner.</summary>
    private static readonly TimeSpan EndpointDeadline = TimeSpan.FromSeconds(60);

    private readonly string _service;
    private readonly string _schema;
    private readonly bool _schedules;

    private readonly SqlServerContainer _sql = new();

    /// <summary>§8.1's two servers, so a coordination key written to the evicting one is caught (§12.4).</summary>
    private readonly RedisContainer? _redisCache;

    private readonly RedisContainer? _redisCoordination;

    // Built in InitializeAsync, because BrokerContextPath, which it needs, can throw.
    private RabbitMqContainer? _rabbit;
    private BrokerManagement? _management;

    private Respawner? _respawner;

    /// <param name="service">The service's name, which names its database, schema and broker account.</param>
    /// <param name="redis">Whether the host claims keys on real Redis (§8.5), not the factory's default.</param>
    /// <param name="schedules">Whether it schedules, which takes §14.1's image for ADR-021's delayed exchange.</param>
    protected ServiceFixture(string service, bool redis = false, bool schedules = false)
    {
        _service = service;
        _schema = service.ToLowerInvariant();
        _schedules = schedules;

        if (!redis)
            return;

        _redisCache = new RedisBuilder(ComposeImage.Of("redis-cache"))
            .WithCommand("--maxmemory-policy", "allkeys-lru")
            .Build();

        _redisCoordination = new RedisBuilder(ComposeImage.Of("redis-coordination"))
            .WithCommand("--maxmemory-policy", "noeviction")
            .Build();
    }

    /// <summary>The service's own database (§7.1), not the container's <c>master</c>.</summary>
    public string ConnectionString { get; private set; } = null!;

    public TFactory Factory { get; private set; } = null!;

    /// <summary>The exit code of the first real migration run.</summary>
    public int FirstRunExitCode { get; private set; } = -1;

    protected string BrokerConnectionString => _rabbit!.GetConnectionString();

    protected string? RedisCacheConnectionString => _redisCache?.GetConnectionString();

    protected string? RedisCoordinationConnectionString => _redisCoordination?.GetConnectionString();

    /// <summary>Runs the service's real §7.4 job host against <paramref name="connectionString"/>.</summary>
    protected abstract Task<int> MigrateAsync(string connectionString);

    protected abstract TFactory CreateFactory();

    /// <summary>The write grant the harness needs past ADR-036's, or null where the imported one serves.</summary>
    protected virtual string? HarnessWrite(string granted) => null;

    protected virtual Task StartStubsAsync() => Task.CompletedTask;

    /// <summary>Puts back the rows a migration inserts, which the reset truncates with every other row.</summary>
    protected virtual Task RestoreMigratedRowsAsync(SqlConnection connection) => Task.CompletedTask;

    protected virtual void ResetStubs()
    {
    }

    protected virtual ValueTask DisposeStubsAsync() => ValueTask.CompletedTask;

    private static string BrokerContextPath()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "Platform.slnx")))
                continue;

            string context = Path.Combine(dir.FullName, "deploy", "compose", "rabbitmq");
            if (!File.Exists(Path.Combine(context, "Dockerfile")))
            {
                throw new InvalidOperationException(
                    $"Found the solution at {dir.FullName} but no Dockerfile at {context} (§14.1, ADR-021).");
            }

            return context;
        }

        throw new InvalidOperationException(
            $"No Platform.slnx above {AppContext.BaseDirectory}; the broker image cannot be built.");
    }

    /// <summary>Grants <see cref="HarnessWrite"/>'s write, keeping the imported configure and read.</summary>
    private async Task WidenWriteForTheHarnessAsync()
    {
        string user = $"{_schema}-svc";
        (string configure, string granted, string read) = ImportedGrant();

        string? write = HarnessWrite(granted);
        if (write is null)
            return;

        // set_permissions is idempotent, so an attempt abandoned at the budget is safe to make again.
        ExecResult result = await DaemonRetry.RetryBoundedAsync(
            ct => _rabbit!.ExecAsync(["rabbitmqctl", "set_permissions", "-p", "/", user, configure, write, read], ct),
            BrokerCallBudget,
            DaemonRetry.Backoff,
            TestContext.Current.CancellationToken);

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Could not widen {user}'s broker permissions for the harness " +
                $"(exit {result.ExitCode}). stdout: {result.Stdout} stderr: {result.Stderr}");
        }

        // The build context's copy, the text the broker imported.
        (string Configure, string Write, string Read) ImportedGrant()
        {
            string path = Path.Combine(BrokerContextPath(), "definitions.json");
            using JsonDocument definitions = JsonDocument.Parse(File.ReadAllText(path));

            foreach (JsonElement entry in definitions.RootElement.GetProperty("permissions").EnumerateArray())
            {
                if (entry.GetProperty("user").GetString() != user || entry.GetProperty("vhost").GetString() != "/")
                    continue;

                return (
                    entry.GetProperty("configure").GetString()!,
                    entry.GetProperty("write").GetString()!,
                    entry.GetProperty("read").GetString()!);
            }

            throw new InvalidOperationException(
                $"{path} grants {user} nothing on the default vhost, so there is no scope to preserve.");
        }
    }

    // The service's own account (ADR-036); the password is §14.1's local-development default.
    private RabbitMqBuilder Account(RabbitMqBuilder broker) =>
        broker.WithUsername($"{_schema}-svc")
            .WithPassword($"local-dev-{_schema}")
            .WithPortBinding(BrokerManagement.Port, true);

    // ValueTask, not Task: xUnit v3 redefined IAsyncLifetime (§12.4).
    public async ValueTask InitializeAsync()
    {
        if (_schedules)
        {
            // §14.1's broker Dockerfile, kept by WithCleanUp(false) so the plugin downloads once per machine.
            IFutureDockerImage image = new ImageFromDockerfileBuilder()
                .WithDockerfileDirectory(BrokerContextPath())
                .WithDockerfile("Dockerfile")
                // A name of this service's own: Testcontainers writes the build context to a file named after
                // the image, and two suites building one name at once race on that file.
                .WithName($"ashamray-test-broker-{_schema}:4.4-delayed")
                .WithCleanUp(false)
                .Build();

            // Assigned before the image builds, so a failed build leaves a container for the teardown.
            _rabbit = Account(new RabbitMqBuilder(image)).Build();
            await DaemonRetry.CreateAsync(image, TestContext.Current.CancellationToken);
        }
        else
        {
            // §14.1's configuration on the stock image, ADR-036's route for a service that does not schedule.
            _rabbit = Account(new RabbitMqBuilder(ComposeImage.BaseOf("rabbitmq")))
                // A second copy of the Dockerfile's COPY targets, which check_permissions.py holds to it (ADR-036).
                .WithResourceMapping(
                    FilePath.Of(Path.Combine(BrokerContextPath(), "definitions.json")),
                    DirectoryPath.Of("/etc/rabbitmq/"))
                .WithResourceMapping(
                    FilePath.Of(Path.Combine(BrokerContextPath(), "20-commerce.conf")),
                    DirectoryPath.Of("/etc/rabbitmq/conf.d/"))
                .Build();
        }

        CancellationToken ct = TestContext.Current.CancellationToken;
        Task[] starting =
        [
            _sql.StartAsync(ct),
            DaemonRetry.StartAsync(_rabbit, ct),
            _redisCache is null ? Task.CompletedTask : DaemonRetry.StartAsync(_redisCache, ct),
            _redisCoordination is null ? Task.CompletedTask : DaemonRetry.StartAsync(_redisCoordination, ct)
        ];
        await Task.WhenAll(starting);

        await WidenWriteForTheHarnessAsync();
        _management = await BrokerManagement.ConnectAsync(_rabbit, ct);
        await StartStubsAsync();

        // The container hands out master; the service owns a database of its own (§7.1), which MigrateAsync creates.
        DbConnectionStringBuilder connection = new() { ConnectionString = _sql.GetConnectionString() };
        connection["Database"] = _service;
        ConnectionString = connection.ConnectionString;

        FirstRunExitCode = await MigrateAsync(ConnectionString);

        Factory = CreateFactory();

        // A table of the test, not a migration, so it never ships to production.
        await ExecuteAsync(
            $"""
            CREATE TABLE {_schema}.TransactionProbe
            (
                Id   uniqueidentifier NOT NULL PRIMARY KEY,
                Note nvarchar(100)    NOT NULL
            );
            """);
    }

    /// <summary>§12.4's reset: truncates the service's schema, then resets its stubs.</summary>
    /// <remarks>
    /// Retries a deadlock between Respawn's delete and a saga transaction still committing, whose lock order
    /// opposes it (ADR-032).
    /// </remarks>
    public async Task ResetAsync()
    {
        await using SqlConnection connection = new(ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        // dbo is excluded, so EF's migration history survives the truncation.
        _respawner ??= await Respawner.CreateAsync(
            connection,
            new RespawnerOptions
            {
                DbAdapter = DbAdapter.SqlServer,
                SchemasToInclude = [_schema]
            });

        // Bounded and small: a reset that keeps losing is not this race and should be seen.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await _respawner.ResetAsync(connection);
                break;
            }
            catch (SqlException e) when (e.Number is DeadlockVictim or ReferenceConflict && attempt < ResetAttempts)
            {
                await Task.Delay(
                    TimeSpan.FromMilliseconds(100 * attempt),
                    TestContext.Current.CancellationToken);
            }
        }

        await RestoreMigratedRowsAsync(connection);
        ResetStubs();
    }

    /// <summary>Runs a statement outside any unit of work; a <c>{0}</c> placeholder is a SQL parameter.</summary>
    public async Task ExecuteAsync(string sql, params object[] parameters)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        TDbContext db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        await db.Database.ExecuteSqlRawAsync(sql, Sized(parameters), TestContext.Current.CancellationToken);
    }

    /// <summary>Reads one scalar outside any unit of work; a <c>{0}</c> placeholder is a SQL parameter.</summary>
    public async Task<T> ScalarAsync<T>(string sql, params object[] parameters)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        TDbContext db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        return await db.Database
            .SqlQueryRaw<T>(sql, Sized(parameters))
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    // EF types a bare decimal as decimal(18,2); an unsized SqlParameter keeps the value's own precision and scale.
    private static object[] Sized(object[] parameters) =>
        [.. parameters.Select(p => p is decimal amount ? new SqlParameter { Value = amount } : p)];

    /// <summary>The migrations EF considers applied, asked through EF rather than its history table.</summary>
    public async Task<string[]> AppliedMigrationsAsync()
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        TDbContext db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        return [.. await db.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken)];
    }

    /// <summary>The host's own map (§9.4), which a service's <c>OutboxRows</c> stages through.</summary>
    public MessageTypeMap MessageTypes =>
        Factory.Services.GetRequiredService<MessageTypeMap>();

    /// <summary>The host's payload format, so a staged row is written the way the dispatcher reads it.</summary>
    public OutboxJson OutboxJson =>
        Factory.Services.GetRequiredService<OutboxJson>();

    /// <summary>Runs exactly one claim-and-deliver pass, with no timers and no waiting.</summary>
    public Task<int> ProcessOutboxBatchAsync() =>
        ProcessStoppableOutboxBatchAsync(TestContext.Current.CancellationToken);

    /// <summary>One pass under the test's own token, to stop part-way; no overload, which xUnit1051 flags.</summary>
    public Task<int> ProcessStoppableOutboxBatchAsync(CancellationToken ct) =>
        Factory.Services
            .GetRequiredService<OutboxDispatcher>()
            .ProcessBatchAsync(ct);

    /// <summary>Every outbox row, untracked, for asserting over.</summary>
    public async Task<IReadOnlyList<OutboxMessage>> OutboxAsync()
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        TDbContext db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        return await db
            .Set<OutboxMessage>()
            .AsNoTracking()
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Writes outbox rows directly, past the staging.</summary>
    public async Task StageOutboxAsync(params OutboxMessage[] rows)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        TDbContext db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        db.Set<OutboxMessage>().AddRange(rows);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Seeds a prior attempt count through the same column the dispatcher writes.</summary>
    public Task SetOutboxAttemptsAsync(Guid messageId, int attempts) =>
        ExecuteAsync(
            $"UPDATE {_schema}.OutboxMessages SET Attempts = {{0}} WHERE MessageId = {{1}};",
            attempts,
            messageId);

    /// <summary>Repoints a row's lane through SQL.</summary>
    public Task SetOutboxLaneAsync(Guid messageId, OutboxLane lane) =>
        ExecuteAsync(
            $"UPDATE {_schema}.OutboxMessages SET Lane = {{0}} WHERE MessageId = {{1}};",
            lane.ToString(),
            messageId);

    /// <summary>Leases a row as another replica's claim would, through the column the claim writes.</summary>
    public Task SetOutboxLeaseAsync(Guid messageId, DateTimeOffset lockedUntil) =>
        ExecuteAsync(
            $"UPDATE {_schema}.OutboxMessages SET LockedUntil = {{0}} WHERE MessageId = {{1}};",
            lockedUntil,
            messageId);

    /// <summary>The engine's own clock, which stamps every back-off, since the container's and the host's can
    /// disagree.</summary>
    public Task<DateTimeOffset> DatabaseNowAsync() =>
        ScalarAsync<DateTimeOffset>("SELECT Value = SYSDATETIMEOFFSET()");

    /// <summary>Clears retry backoff leases, so the next pass is gated only by the attempt cap.</summary>
    public Task ExpireOutboxLeasesAsync() =>
        ExecuteAsync($"UPDATE {_schema}.OutboxMessages SET LockedUntil = NULL WHERE ProcessedAt IS NULL;");

    /// <summary>The migrated outbox key's identity flag and default, read from the catalogue (ADR-180).</summary>
    public Task<string> OutboxKeyGenerationAsync() =>
        ScalarAsync<string>(
            $"""
            SELECT Value = CONCAT(c.is_identity, ':', d.definition)
            FROM sys.columns c
            LEFT JOIN sys.default_constraints d
                ON d.object_id = c.default_object_id
            WHERE c.object_id = OBJECT_ID(N'{_schema}.OutboxMessages')
                AND c.name = 'Id'
            """);

    /// <summary>The migrated claim index's key columns in order, read from the catalogue (ADR-180).</summary>
    public Task<string> OutboxClaimIndexKeyAsync() =>
        ScalarAsync<string>(
            $"""
            SELECT Value = STRING_AGG(c.name, ',') WITHIN GROUP (ORDER BY ic.key_ordinal)
            FROM sys.indexes i
            INNER JOIN sys.index_columns ic
                ON ic.object_id = i.object_id
                AND ic.index_id = i.index_id
                AND ic.key_ordinal > 0
            INNER JOIN sys.columns c
                ON c.object_id = ic.object_id
                AND c.column_id = ic.column_id
            WHERE i.object_id = OBJECT_ID(N'{_schema}.OutboxMessages')
                AND i.name = 'IX_Outbox_Unprocessed'
            """);

    /// <summary>Empties this database's plan cache, so the next read compiles against the table as it is.</summary>
    public Task ClearPlanCacheAsync() =>
        ExecuteAsync("ALTER DATABASE SCOPED CONFIGURATION CLEAR PROCEDURE_CACHE;");

    /// <summary>Every index read by the cached plans of statements matching a pattern, sorted (ADR-195).</summary>
    public Task<string> CachedPlanIndexesAsync(string statementLike) =>
        ScalarAsync<string>(
            """
            SELECT Value = ISNULL(STRING_AGG(read_index.name, ',') WITHIN GROUP (ORDER BY read_index.name), '')
            FROM (
                SELECT DISTINCT name = plan_object.n.value('@Index', 'nvarchar(128)')
                FROM sys.dm_exec_query_stats s
                CROSS APPLY sys.dm_exec_sql_text(s.sql_handle) t
                CROSS APPLY sys.dm_exec_query_plan(s.plan_handle) p
                CROSS APPLY p.query_plan.nodes('//*:RelOp/*/*:Object') plan_object(n)
                WHERE t.text LIKE {0}
                    AND t.text NOT LIKE '%dm_exec_query_stats%'
            ) read_index
            """,
            statementLike);

    /// <summary>Every index of the migrated inbox by name, read from the catalogue (ADR-186).</summary>
    public Task<string> InboxIndexesAsync() =>
        ScalarAsync<string>(
            $"""
            SELECT Value = STRING_AGG(name, ',') WITHIN GROUP (ORDER BY name)
            FROM sys.indexes
            WHERE object_id = OBJECT_ID(N'{_schema}.InboxMessages')
                AND index_id > 0
            """);

    /// <summary>Every inbox row, untracked, for asserting over (§9.5).</summary>
    public async Task<IReadOnlyList<InboxMessage>> InboxAsync()
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        TDbContext db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        return await db
            .Set<InboxMessage>()
            .AsNoTracking()
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>The inbox rows one message wrote, untracked (§9.5), so other tests' rows are no part of it.</summary>
    public async Task<IReadOnlyList<InboxMessage>> InboxAsync(Guid messageId)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        TDbContext db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        return await db
            .Set<InboxMessage>()
            .AsNoTracking()
            .Where(m => m.MessageId == messageId)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Every idempotency marker, untracked, for asserting over (§8.5).</summary>
    public async Task<IReadOnlyList<IdempotencyMarker>> IdempotencyMarkersAsync()
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        TDbContext db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        return await db
            .Set<IdempotencyMarker>()
            .AsNoTracking()
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Writes inbox rows directly, past the filter.</summary>
    public async Task StageInboxAsync(params InboxMessage[] rows)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        TDbContext db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        db.Set<InboxMessage>().AddRange(rows);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Deletes the row one delivery left, as a crash after its command committed would have (§9.5).</summary>
    public async Task ForgetInboxAsync(Guid messageId, string endpoint)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        TDbContext db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        int deleted = await db
            .Set<InboxMessage>()
            .Where(m => m.MessageId == messageId && m.Endpoint == endpoint)
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);

        // None deleted would make the redelivery a suppressed one, and the test a copy of the inbox's own.
        if (deleted != 1)
        {
            throw new InvalidOperationException(
                $"Expected one inbox row for {messageId} on {endpoint}; found {deleted}.");
        }
    }

    /// <summary>Writes idempotency markers directly, for tests about the purge rather than §8.5.</summary>
    public async Task StageIdempotencyMarkersAsync(params IdempotencyMarker[] rows)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        TDbContext db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        db.Set<IdempotencyMarker>().AddRange(rows);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>§8.5's registered claim store, the one ADR-039's purge asks.</summary>
    public IIdempotencyStore IdempotencyClaims =>
        Factory.Services.GetRequiredService<IIdempotencyStore>();

    /// <summary>Marks an outbox row processed at <paramref name="processedAt"/>.</summary>
    public Task SetOutboxProcessedAtAsync(Guid messageId, DateTimeOffset processedAt) =>
        ExecuteAsync(
            $"UPDATE {_schema}.OutboxMessages SET ProcessedAt = {{0}} WHERE MessageId = {{1}};",
            processedAt,
            messageId);

    /// <summary>Runs exactly one retention pass over every table, with no timers and no waiting.</summary>
    public Task<(int Outbox, int Inbox, int Idempotency)> PurgeRetentionAsync() =>
        Factory.Services
            .GetRequiredService<RetentionPurgeService>()
            .PurgeAsync(TestContext.Current.CancellationToken);

    /// <summary>One pass under a policy of the test's own, for batching edges the registered one cannot show.</summary>
    public Task<(int Outbox, int Inbox, int Idempotency)> PurgeWithAsync(RetentionPolicy policy) =>
        PurgeWithAsync(policy, Factory.Services.GetRequiredService<IIdempotencyStore>());

    /// <summary>The same pass with the claim store substituted, so a test acts between select and delete.</summary>
    /// <remarks>The pass calls <see cref="IIdempotencyStore.UnheldAsync"/> between the two (ADR-039).</remarks>
    public Task<(int Outbox, int Inbox, int Idempotency)> PurgeWithAsync(
        RetentionPolicy policy,
        IIdempotencyStore claims)
    {
        RetentionPurgeService purge = new(
            Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            Factory.Services.GetRequiredService<InboxTable>(),
            policy,
            Factory.Services.GetRequiredService<ILogger<RetentionPurgeService>>(),
            outbox: Factory.Services.GetService<OutboxTable>(),
            markers: Factory.Services.GetRequiredService<IdempotencyMarkerTable>(),
            claims: claims);

        return purge.PurgeAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// One pass with the registered clock moved by <paramref name="skew"/> and the server's, which ages a
    /// marker (ADR-038), left alone.
    /// </summary>
    public Task<(int Outbox, int Inbox, int Idempotency)> PurgeWithSkewedClockAsync(
        RetentionPolicy policy,
        TimeSpan skew)
    {
        RetentionPurgeService purge = new(
            new SkewedScopeFactory(
                Factory.Services.GetRequiredService<IServiceScopeFactory>(),
                new SkewedClock(skew)),
            Factory.Services.GetRequiredService<InboxTable>(),
            policy,
            Factory.Services.GetRequiredService<ILogger<RetentionPurgeService>>(),
            outbox: Factory.Services.GetService<OutboxTable>(),
            markers: Factory.Services.GetService<IdempotencyMarkerTable>(),
            claims: Factory.Services.GetService<IIdempotencyStore>());

        return purge.PurgeAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Running rather than frozen, because the pass compares against rows staged in real time.</summary>
    private sealed class SkewedClock(TimeSpan skew) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => TimeProvider.System.GetUtcNow() + skew;
    }

    private sealed class SkewedScopeFactory(IServiceScopeFactory inner, TimeProvider clock)
        : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new SkewedScope(inner.CreateScope(), clock);
    }

    /// <summary>Also <see cref="IAsyncDisposable"/>, because the purge's scope holds a <c>DbContext</c>.</summary>
    private sealed class SkewedScope : IServiceScope, IAsyncDisposable
    {
        private readonly IServiceScope _inner;

        public SkewedScope(IServiceScope inner, TimeProvider clock)
        {
            _inner = inner;
            ServiceProvider = new SkewedProvider(inner.ServiceProvider, clock);
        }

        public IServiceProvider ServiceProvider { get; }

        public void Dispose() => _inner.Dispose();

        public async ValueTask DisposeAsync()
        {
            if (_inner is IAsyncDisposable disposable)
            {
                await disposable.DisposeAsync();
                return;
            }

            _inner.Dispose();
        }
    }

    /// <summary>Not <c>ISupportRequiredService</c>, which <c>GetRequiredService</c> does without.</summary>
    private sealed class SkewedProvider(IServiceProvider inner, TimeProvider clock) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(TimeProvider) ? clock : inner.GetService(serviceType);
    }

    /// <summary>Rewrites the marker under <paramref name="key"/> with its own <c>CommittedAt</c> (ADR-041).</summary>
    public Task ReplaceIdempotencyMarkerAsync(string key) =>
        ExecuteAsync(
            $$"""
            DECLARE @committedAt datetimeoffset(7);

            SELECT @committedAt = CommittedAt
            FROM {{_schema}}.IdempotencyMarkers
            WHERE [Key] = {0};

            DELETE FROM {{_schema}}.IdempotencyMarkers WHERE [Key] = {0};

            INSERT INTO {{_schema}}.IdempotencyMarkers ([Key], CommittedAt)
            VALUES ({0}, @committedAt);
            """,
            key);

    /// <summary>The <c>rowversion</c> the purge identifies one marker by.</summary>
    public Task<byte[]?> IdempotencyMarkerVersionAsync(string key) =>
        ScalarAsync<byte[]?>(
            $"SELECT Value = RowVersion FROM {_schema}.IdempotencyMarkers WHERE [Key] = {{0}}",
            key);

    /// <summary>Markers §8.5 holds for one key.</summary>
    public Task<int> IdempotencyMarkerCountAsync(string key) =>
        ScalarAsync<int>(
            $"SELECT Value = COUNT(*) FROM {_schema}.IdempotencyMarkers WHERE [Key] = {{0}}",
            key);

    /// <summary>Rows the transaction probe holds for one id.</summary>
    public Task<int> ProbeRowCountAsync(Guid id) =>
        ScalarAsync<int>($"SELECT Value = COUNT(*) FROM {_schema}.TransactionProbe WHERE Id = {{0}}", id);

    /// <summary>Restarts the broker and the host that uses it, and returns when the broker went down.</summary>
    public async Task<DateTimeOffset> RestartBrokerAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        await Factory.DisposeAsync();
        await _rabbit!.StopAsync(ct);
        DateTimeOffset down = DateTimeOffset.UtcNow;

        await DaemonRetry.StartAsync(_rabbit, ct);
        _management!.Dispose();
        _management = await BrokerManagement.ConnectAsync(_rabbit, ct);

        // Docker gives a restarted container a new host port, which the first host never learns.
        Factory = CreateFactory();
        await WaitForEndpointsAsync();
        return down;
    }

    /// <summary>Starts the host and waits until its receive endpoints have bound their queues (§13.5).</summary>
    /// <remarks>
    /// The host does not wait for its bus, and the broker drops an event no queue is bound for yet (§6.6).
    /// </remarks>
    public async Task WaitForEndpointsAsync()
    {
        BusHealthStatus health = await Factory.Services
            .GetRequiredService<IBusControl>()
            .WaitForHealthStatus(BusHealthStatus.Healthy, EndpointDeadline);

        if (health != BusHealthStatus.Healthy)
            throw new InvalidOperationException($"{_service}'s bus is {health} after {EndpointDeadline}.");
    }

    /// <summary>Messages a queue holds, read from the broker, or zero when the queue does not exist yet.</summary>
    public Task<int> QueueDepthAsync(string queue) =>
        _management!.QueueDepthAsync(queue, TestContext.Current.CancellationToken);

    /// <summary>The exchanges bound to one queue, read from the broker itself.</summary>
    public async Task<string[]> BindingsAsync(string queue) =>
    [
        .. (await BrokerBindingsAsync())
            .Where(binding => binding.Destination == queue)
            .Select(binding => binding.Source)
    ];

    /// <summary>Every binding on the default vhost.</summary>
    protected Task<IReadOnlyList<(string Source, string Destination, string Kind)>> BrokerBindingsAsync() =>
        _management!.BindingsAsync(TestContext.Current.CancellationToken);

    /// <summary>One account's grant on the default vhost, as the broker holds it rather than as a file says.</summary>
    public async Task<(string Configure, string Write, string Read)> BrokerPermissionsAsync(string user) =>
        (await _management!.PermissionsAsync(user, TestContext.Current.CancellationToken)).Single();

    /// <summary>Privacy's receive side of <c>privacy-completions</c>: its queue and its same-name exchange.</summary>
    /// <remarks>
    /// A holder sends to the exchange and binds nothing (ADR-190), so until Privacy has bound its queue a completion
    /// is dropped. This declares it as Privacy's own account, whose password is §14.1's local-development default.
    /// </remarks>
    public async Task DeclarePrivacyCompletionsAsync()
    {
        const string owner = "privacy";
        UriBuilder broker = new(BrokerConnectionString) { UserName = $"{owner}-svc", Password = $"local-dev-{owner}" };

        // A bus per attempt, since a start cancelled at the budget stops the bus it was starting.
        await DaemonRetry.RetryBoundedAsync(
            ct => Bus.Factory
                .CreateUsingRabbitMq(cfg =>
                {
                    cfg.Host(broker.Uri);
                    cfg.DeployTopologyOnly = true;
                    cfg.ReceiveEndpoint("privacy-completions", _ => { });
                })
                .DeployAsync(ct),
            BrokerCallBudget,
            DaemonRetry.Backoff,
            TestContext.Current.CancellationToken);
    }

    /// <summary>Imports a definitions file of §14.1's broker directory beside the platform's, as ADR-273 has an
    /// adopter do, and returns its one account's address.</summary>
    public async Task<Uri> ImportBrokerAccountAsync(string file)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        JsonNode definitions = JsonNode.Parse(
            await File.ReadAllTextAsync(Path.Combine(BrokerContextPath(), file), ct))!;
        JsonNode user = definitions["users"]!.AsArray().Single()!;
        string account = user["name"]!.GetValue<string>();

        // The shipped file logs nobody in, so the hash goes in as an adopter's does.
        user["password_hash"] = BrokerManagement.HashOf($"local-dev-{account}");

        string target = $"/tmp/{file}";
        await _rabbit!.CopyAsync(Encoding.UTF8.GetBytes(definitions.ToJsonString()), target, ct: ct);
        ExecResult import = await DaemonRetry.RetryBoundedAsync(
            token => _rabbit!.ExecAsync(["rabbitmqctl", "import_definitions", target], token),
            BrokerCallBudget,
            DaemonRetry.Backoff,
            ct);
        if (import.ExitCode != 0)
            throw new InvalidOperationException($"The broker refused {file}: {import.Stdout} {import.Stderr}");

        // The import returns before it is applied, and it applies a user before the user's grant.
        DateTimeOffset deadline = DateTimeOffset.UtcNow + BrokerCallBudget;
        string prefix = $"{account[..account.LastIndexOf('-')]}-";
        while (!(await _management!.PermissionsAsync(account, ct)).Any(grant =>
            $"{grant.Configure} {grant.Write} {grant.Read}".Contains(prefix, StringComparison.Ordinal)))
        {
            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException($"{file} was not applied within {BrokerCallBudget}.");

            await Task.Delay(TimeSpan.FromMilliseconds(200), ct);
        }

        return new UriBuilder(BrokerConnectionString) { UserName = account, Password = $"local-dev-{account}" }.Uri;
    }

    public async ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);

        // Each teardown runs even when an earlier one throws, so no container outlives a failed disposal.
        try
        {
            Factory?.Dispose();
        }
        finally
        {
            try
            {
                await DisposeStubsAsync();
            }
            finally
            {
                try
                {
                    await _sql.DisposeAsync();
                }
                finally
                {
                    try
                    {
                        _management?.Dispose();

                        // Null when BrokerContextPath() or the builder chain threw before the assignment.
                        if (_rabbit is not null)
                            await _rabbit.DisposeAsync();
                    }
                    finally
                    {
                        try
                        {
                            if (_redisCache is not null)
                                await _redisCache.DisposeAsync();
                        }
                        finally
                        {
                            if (_redisCoordination is not null)
                                await _redisCoordination.DisposeAsync();
                        }
                    }
                }
            }
        }
    }
}
