using Payments.Application;
using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Infrastructure;
using Payments.Infrastructure.Persistence;
using Payments.Infrastructure.Persistence.Migrations;
using Payments.TestSupport;
using Common.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>The migrator, §13.5's readiness and §6.3's unit of work against a real engine (ADR-010).</summary>
[Collection(nameof(IntegrationCollection))]
public class DatabaseSmokeTests(ServiceFixture fixture)
{
    [Fact]
    public async Task Migrator_exits_zero_and_creates_the_schema()
    {
        // The fixture ran the real §7.4 job against an empty server, so this is its own outcome.
        fixture.FirstRunExitCode.ShouldBe(0);

        int schema = await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM sys.schemas WHERE name = 'payments'");
        schema.ShouldBe(1, "InitialCreate's hand-written EnsureSchema is what creates it");

        // Named and ordered, since a count passes on a shorter prefix applied twice. The first seven and the
        // trace-context, sequential-key, random-key, inbox-index and claim-index ones are wiring every service
        // has; the rest are its own (§3.2).
        string[] applied = await fixture.AppliedMigrationsAsync();
        applied.Length.ShouldBe(43);
        applied[0].ShouldEndWith("_InitialCreate");
        applied[1].ShouldEndWith("_AddOutbox");
        applied[2].ShouldEndWith("_AddInbox");
        applied[3].ShouldEndWith("_AddOutboxRetentionIndex");
        applied[4].ShouldEndWith("_AddIdempotencyMarkers");
        applied[5].ShouldEndWith("_IdempotencyMarkerCommittedAtDefault");
        applied[6].ShouldEndWith("_AddIdempotencyMarkerRowVersion");
        applied[7].ShouldEndWith("_AddPaymentOrders");
        applied[8].ShouldEndWith("_AddPaymentIntents");
        applied[9].ShouldEndWith("_AddRefunds");
        applied[10].ShouldEndWith("_AddOutboxTraceContext");
        applied[11].ShouldEndWith("_AddPersonalDataErasures");
        applied[12].ShouldEndWith("_AddPaymentOrderErasedUnder");
        applied[13].ShouldEndWith("_AddPersonalDataErasureClosedAt");
        applied[14].ShouldEndWith("_OptimizeOutboxKeyForSequentialInserts");
        applied[15].ShouldEndWith("_KeyOutboxOnRandomId");
        applied[16].ShouldEndWith("_DropInboxHandledAtIndex");
        applied[17].ShouldEndWith("_IncludeProcessedAtInClaimIndex");
        applied[18].ShouldEndWith("_AddIntentChannel");
        applied[19].ShouldEndWith("_AddIntentAction");
        applied[20].ShouldEndWith("_AddNotificationLog");
        applied[21].ShouldEndWith("_BinaryIntentReference");
        applied[22].ShouldEndWith("_DropIntentChannelDefault");
        applied[23].ShouldEndWith("_AddIntentCheckSchedule");
        applied[24].ShouldEndWith("_AddIntentLateReturn");
        applied[25].ShouldEndWith("_AddIntentCapture");
        applied[26].ShouldEndWith("_ReshapeRefunds");
        applied[27].ShouldEndWith("_AddAcceptedRefundIndex");
        applied[28].ShouldEndWith("_AddOnDeliveryIndex");
        applied[29].ShouldEndWith("_AddPaymentOrderAuthorisationAmount");
        applied[30].ShouldEndWith("_AddPaymentOrderRevision");
        applied[31].ShouldEndWith("_AddIntentRefundIdKey");
        applied[32].ShouldEndWith("_AddRefundLines");
        applied[33].ShouldEndWith("_AddPaymentIntentTraceContext");
        applied[34].ShouldEndWith("_AddSupplementaryPayments");
        applied[35].ShouldEndWith("_AddPaymentOrderDispatchedAt");
        applied[36].ShouldEndWith("_AddPaymentOrdersCustomerIdIndex");
        applied[37].ShouldEndWith("_AddRefundAwaitsAnswer");
        applied[38].ShouldEndWith("_AddRefundRequestedBy");
        applied[39].ShouldEndWith("_AddPaymentOrderAttempt");
        applied[40].ShouldEndWith("_AddIntentEndSaid");
        applied[41].ShouldEndWith("_AddIntentUndoneStart");
        applied[42].ShouldEndWith("_AddPaymentOrderChannel");
    }

    [Fact]
    public async Task A_pending_intent_round_trips_with_its_action_and_loses_it_when_authorised()
    {
        OrderId order = OrderId.New();
        DateTimeOffset now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        PaymentAction action = new(PaymentAction.Display, "CODE-" + new string('x', 2000), now.AddMinutes(15));
        CancellationToken ct = TestContext.Current.CancellationToken;

        await using (AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope())
        {
            PaymentsDbContext db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
            PaymentIntent opened = PaymentIntent.Open(PaymentIntentId.First(order), 42.10m, "EUR", "default", now);
            opened.RequireAction("psp_1", action, now);
            db.Add(opened);
            await db.SaveChangesAsync(ct);
        }

        await using (AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope())
        {
            PaymentsDbContext db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
            PaymentIntent read = await db.Set<PaymentIntent>().SingleAsync(i => i.Order == order, ct);

            read.Status.ShouldBe(PaymentIntentStatus.Pending);
            read.Action.ShouldBe(action);

            read.Authorise("psp_1", now.AddMinutes(1)).ShouldBeTrue();
            await db.SaveChangesAsync(ct);
        }

        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM payments.PaymentIntents
            WHERE OrderId = {0}
                AND Status = 'Authorised'
                AND ActionKind IS NULL
                AND ActionValue IS NULL
                AND ActionExpiresAt IS NULL
            """,
            order.Value))
            .ShouldBe(1, "a bearer value is not kept past the status that could use it");
    }

    [Fact]
    public async Task An_intent_keeps_its_refund_id_key_and_a_row_written_without_one_is_given_its_own()
    {
        // ADR-325: an amendment's refund id is derived from the key, so a key the domain drew must come back.
        OrderId order = OrderId.New();
        PaymentIntent opened = PaymentIntent.Open(
            PaymentIntentId.First(order),
            42.10m,
            "EUR",
            "default",
            DateTimeOffset.UtcNow);
        CancellationToken ct = TestContext.Current.CancellationToken;

        await using (AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope())
        {
            PaymentsDbContext db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
            db.Add(opened);
            await db.SaveChangesAsync(ct);
        }

        (await fixture.ScalarAsync<Guid>(
            "SELECT Value = RefundIdKey FROM payments.PaymentIntents WHERE OrderId = {0}",
            order.Value))
            .ShouldBe(opened.RefundIdKey);

        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentIntents (OrderId, Amount, Currency, Channel, Status, CreatedAt)
            VALUES
                ({0}, 10, 'EUR', 'default', 'Pending', SYSDATETIMEOFFSET()),
                ({1}, 10, 'EUR', 'default', 'Pending', SYSDATETIMEOFFSET());
            """,
            first,
            second);

        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(DISTINCT RefundIdKey)
            FROM payments.PaymentIntents
            WHERE OrderId IN ({0}, {1})
                AND RefundIdKey <> '00000000-0000-0000-0000-000000000000'
            """,
            first,
            second))
            .ShouldBe(2, "a script's insert names no key, and each row draws its own");
    }

    [Fact]
    public async Task The_migrator_creates_the_intent_table_with_its_rowversion()
    {
        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM sys.columns
            WHERE object_id = OBJECT_ID('payments.PaymentIntents')
                AND name = 'RowVersion'
                AND system_type_id = TYPE_ID('timestamp')
            """))
            .ShouldBe(1);
    }

    [Fact]
    public async Task The_migrator_indexes_only_the_intents_a_check_is_owed_for()
    {
        // ADR-252: the loop's claim reads this index, which stays the size of what is still waiting.
        (await fixture.ScalarAsync<string>(
            """
            SELECT Value = i.filter_definition
            FROM sys.indexes AS i
            WHERE i.object_id = OBJECT_ID('payments.PaymentIntents')
                AND i.name = 'IX_PaymentIntents_NextCheckAt'
            """))
            .ShouldBe("([NextCheckAt] IS NOT NULL)");

        // The claim's lease test reads LockedUntil from the index rather than the table.
        (await fixture.ScalarAsync<string>(
            """
            SELECT Value = STRING_AGG(c.name, ',')
            FROM sys.indexes AS i
            INNER JOIN sys.index_columns AS ic
                ON ic.object_id = i.object_id
                AND ic.index_id = i.index_id
                AND ic.is_included_column = 1
            INNER JOIN sys.columns AS c
                ON c.object_id = ic.object_id
                AND c.column_id = ic.column_id
            WHERE i.object_id = OBJECT_ID('payments.PaymentIntents')
                AND i.name = 'IX_PaymentIntents_NextCheckAt'
            """))
            .ShouldBe("LockedUntil");

        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM sys.columns
            WHERE object_id = OBJECT_ID('payments.PaymentIntents')
                AND name IN (
                    'NextCheckAt', 'LockedUntil', 'CheckAttempts', 'PaidAfterCancellationReportedAt',
                    'PaidAfterCancellationReturnedAt')
            """))
            .ShouldBe(5);
    }

    [Fact]
    public async Task The_check_schedule_migration_backfills_only_the_intents_still_owed_a_check()
    {
        // ADR-252: rows written before the migration hold no NextCheckAt, so its UPDATE is what schedules them. A
        // scratch database of its own, because the fixture's is already past the migration.
        DbConnectionStringBuilder scratch = new() { ConnectionString = fixture.ConnectionString };
        scratch["Database"] = "PaymentsBackfill" + Guid.NewGuid().ToString("N");
        CancellationToken ct = TestContext.Current.CancellationToken;

        await using PaymentsDbContext db = new(
            new DbContextOptionsBuilder<PaymentsDbContext>().UseSqlServer(scratch.ConnectionString).Options);
        IMigrator migrator = db.GetService<IMigrator>();

        try
        {
            await migrator.MigrateAsync(MigrationId<DropIntentChannelDefault>(), ct);

            // Each row's channel names its case; the old pending one shows the grace binds only a cancellation.
            await db.Database.ExecuteSqlRawAsync(
                """
                DECLARE @now datetimeoffset(7) = SYSDATETIMEOFFSET();

                INSERT INTO payments.PaymentIntents (OrderId, Amount, Currency, Channel, Status, Reference, CreatedAt)
                VALUES
                    (NEWID(), 10, 'EUR', 'pending-old',         'Pending',    NULL,     DATEADD(hour, -25, @now)),
                    (NEWID(), 10, 'EUR', 'authorised',          'Authorised', 'psp_a',  DATEADD(hour, -1, @now)),
                    (NEWID(), 10, 'EUR', 'cancelled-recent',    'Cancelled',  'psp_r',  DATEADD(hour, -1, @now)),
                    (NEWID(), 10, 'EUR', 'cancelled-old',       'Cancelled',  'psp_o',  DATEADD(hour, -25, @now)),
                    (NEWID(), 10, 'EUR', 'cancelled-unstarted', 'Cancelled',  NULL,     DATEADD(hour, -1, @now));
                """,
                ct);

            await migrator.MigrateAsync(MigrationId<AddIntentCheckSchedule>(), ct);

            (await db.Database
                .SqlQueryRaw<string>(
                    """
                    SELECT Value = STRING_AGG(Channel, ',') WITHIN GROUP (ORDER BY Channel)
                    FROM payments.PaymentIntents
                    WHERE NextCheckAt = CreatedAt
                    """)
                .SingleAsync(ct))
                .ShouldBe("cancelled-recent,pending-old");

            (await db.Database
                .SqlQueryRaw<int>("SELECT Value = COUNT(*) FROM payments.PaymentIntents WHERE NextCheckAt IS NOT NULL")
                .SingleAsync(ct))
                .ShouldBe(2, "a settled intent, or a cancelled one no provider holds, owes no check");
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(ct);
        }
    }

    private static string MigrationId<TMigration>()
        where TMigration : Migration =>
        typeof(TMigration).GetCustomAttribute<MigrationAttribute>()!.Id;

    [Fact]
    public async Task The_migrator_creates_the_refund_table_with_its_money_and_no_rowversion()
    {
        // Inserted once and never updated, so the order record's lock serialises it and no token is needed.
        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM sys.columns
            WHERE object_id = OBJECT_ID('payments.Refunds')
                AND name IN ('OrderId', 'Reference', 'Amount', 'Currency', 'VoidedAt')
            """))
            .ShouldBe(5);

        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM sys.columns
            WHERE object_id = OBJECT_ID('payments.Refunds')
                AND system_type_id = TYPE_ID('timestamp')
            """))
            .ShouldBe(0, "the record's lock serialises the insert; no rowversion");
    }

    [Fact]
    public async Task Migrating_twice_applies_nothing_and_still_exits_zero()
    {
        // §7.4 reruns this on every deploy, so applying nothing has to succeed.
        int exitCode = await ServiceFixture.RunMigratorAsync(fixture.ConnectionString);

        exitCode.ShouldBe(0);
    }

    [Fact]
    public async Task Migrator_fails_when_only_the_runtime_connection_string_is_set()
    {
        // §7.1's split is a boundary only while the migrator reads its own key.
        int exitCode = await ServiceFixture.RunMigratorAsync(
            migratorConnectionString: null,
            runtimeConnectionString: fixture.ConnectionString);

        exitCode.ShouldBe(1);
    }

    [Fact]
    public async Task Ready_probe_reaches_200_once_the_bus_connects()
    {
        // A poll: WaitUntilStarted is false, so a 503 while the bus connects is designed, and the flip is the claim.
        using HttpClient client = fixture.Factory.CreateClient();

        HttpStatusCode status = HttpStatusCode.ServiceUnavailable;
        Stopwatch stopwatch = Stopwatch.StartNew();

        while (stopwatch.Elapsed < TimeSpan.FromSeconds(30))
        {
            using HttpResponseMessage response =
                await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
            status = response.StatusCode;

            if (status == HttpStatusCode.OK)
                break;

            await Task.Delay(TimeSpan.FromMilliseconds(250), TestContext.Current.CancellationToken);
        }

        status.ShouldBe(HttpStatusCode.OK, "SQL is up and the bus should finish connecting inside the deadline");
    }

    [Fact]
    public async Task ExecuteAsync_commits_a_raw_write_when_the_operation_succeeds()
    {
        Guid id = Guid.CreateVersion7();

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                await InsertProbeAsync(unitOfWork, id, ct);
                return Result.Success();
            },
            TestContext.Current.CancellationToken);

        int rows = await fixture.ProbeRowCountAsync(id);
        rows.ShouldBe(1);
    }

    [Fact]
    public async Task ExecuteAsync_rolls_back_a_raw_write_when_the_operation_fails()
    {
        // §6.3's guard in EfUnitOfWork: declining SaveChanges cannot take back what ExecuteRawAsync already sent.
        Guid id = Guid.CreateVersion7();

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        Result result = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                await InsertProbeAsync(unitOfWork, id, ct);
                return Result.Failure(Error.Rule("probe.rejected", "The operation rejected the command."));
            },
            TestContext.Current.CancellationToken);

        result.IsFailure.ShouldBeTrue();

        int rows = await fixture.ProbeRowCountAsync(id);
        rows.ShouldBe(0, "a rejected command must leave no row behind, by either route");
    }

    [Fact]
    public async Task The_behaviour_leaves_no_row_when_a_handler_writes_raw_and_then_fails()
    {
        // The full §6.3 stack, proving the behaviour is what opens the unit and declines the commit.
        Guid id = Guid.CreateVersion7();

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        IDomainEventDispatcher dispatcher =
            scope.ServiceProvider.GetRequiredService<IDomainEventDispatcher>();

        TransactionBehavior<ProbeCommand, Result> behaviour = new(
            unitOfWork,
            dispatcher,
            scope.ServiceProvider.GetRequiredService<IIdempotencyMarkerStore>(),
            scope.ServiceProvider.GetRequiredService<IdempotencyContext>());
        CancellationToken ct = TestContext.Current.CancellationToken;

        Result result = await behaviour.HandleAsync(
            new ProbeCommand(),
            async () =>
            {
                await InsertProbeAsync(unitOfWork, id, ct);
                return Result.Failure(Error.Rule("probe.rejected", "The handler rejected the command."));
            },
            ct);

        result.IsFailure.ShouldBeTrue();

        int rows = await fixture.ProbeRowCountAsync(id);
        rows.ShouldBe(0, "the behaviour must decline the commit, and the rollback must take the raw write");
    }

    [Fact]
    public async Task ExecuteRawAsync_outside_a_unit_of_work_throws_rather_than_autocommitting()
    {
        // Without the guard SQL Server autocommits a write handed a null transaction, so both the throw and the
        // empty table are asserted.
        Guid id = Guid.CreateVersion7();

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        unitOfWork.HasActiveTransaction.ShouldBeFalse();

        await Should.ThrowAsync<InvalidOperationException>(
            () => InsertProbeAsync(unitOfWork, id, TestContext.Current.CancellationToken));

        int rows = await fixture.ProbeRowCountAsync(id);
        rows.ShouldBe(0, "the guard must refuse the write, not merely report it afterwards");
    }

    [Fact]
    public async Task A_transient_fault_retries_the_whole_unit_and_commits_it_once()
    {
        // The unmanaged half: attempt 1's raw write must roll back with its transaction.
        Guid id = Guid.CreateVersion7();
        int attempts = 0;

        await using ServiceProvider provider = BuildFaultInjectingProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        Result result = await unitOfWork.ExecuteAsync(
            async token =>
            {
                attempts++;
                await InsertProbeAsync(unitOfWork, id, token);
                if (attempts == 1)
                    throw new FakeTransientException();
                return Result.Success();
            },
            TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        attempts.ShouldBe(2, "the strategy must re-run the delegate, not surface the fault");

        int rows = await fixture.ProbeRowCountAsync(id);
        rows.ShouldBe(1, "attempt 1's write rolls back; attempt 2's commits exactly once");
    }

    [Fact]
    public async Task A_transient_fault_does_not_double_apply_a_tracked_mutation()
    {
        // The identity-map half: EF keeps tracked state across a rollback, which is why EfUnitOfWork clears it.
        Guid id = Guid.CreateVersion7();

        await using ServiceProvider provider = BuildFaultInjectingProvider();

        await using (AsyncServiceScope seedScope = provider.CreateAsyncScope())
        {
            PaymentsDbContext seed = seedScope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
            seed.Add(new TrackedProbe { Id = id, Note = "committed" });
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        PaymentsDbContext db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        int attempts = 0;

        Result result = await unitOfWork.ExecuteAsync(
            async token =>
            {
                attempts++;
                TrackedProbe probe = await db.Set<TrackedProbe>().SingleAsync(p => p.Id == id, token);
                probe.Note += "+once";                                   // the domain method
                if (attempts == 1)
                    throw new FakeTransientException();
                await unitOfWork.SaveChangesAsync(token);
                return Result.Success();
            },
            TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        attempts.ShouldBe(2);

        string note = await fixture.ScalarAsync<string>(
            "SELECT Value = Note FROM payments.TransactionProbe WHERE Id = {0}",
            id);
        note.ShouldBe(
            "committed+once",
            "attempt 2 must read committed state, not attempt 1's mutation out of the identity map");
    }

    /// <summary>
    /// AddPaymentsInfrastructure over the fixture's database, with a strategy that retries the marker and a model
    /// carrying <see cref="TrackedProbe"/>.
    /// </summary>
    private ServiceProvider BuildFaultInjectingProvider()
    {
        ServiceCollection services = new();
        services.AddPaymentsInfrastructure(
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Payments"] = fixture.ConnectionString,
                        // AddMassTransitMessaging throws without it; unreachable (§12.4), since no bus starts here.
                        ["ConnectionStrings:RabbitMq"] = "amqp://guest:guest@payments-rabbit.invalid:5672"
                    })
                .Build(),
            PaymentsHost.Api);

        ServiceDescriptor options =
            services.Single(d => d.ServiceType == typeof(DbContextOptions<PaymentsDbContext>));
        services.Remove(options);
        services.AddDbContext<PaymentsDbContext>(o => o
            .UseSqlServer(
                fixture.ConnectionString,
                sql => sql.ExecutionStrategy(deps => new MarkerRetryingStrategy(deps)))
            .ReplaceService<IModelCustomizer, ProbeModelCustomizer>());

        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task HasActiveTransaction_is_false_outside_the_unit_and_true_inside_it()
    {
        // The guard TransactionBehavior reads to avoid a second transaction on a nested dispatch.
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        unitOfWork.HasActiveTransaction.ShouldBeFalse();

        bool inside = await unitOfWork.ExecuteAsync(
            _ => Task.FromResult(unitOfWork.HasActiveTransaction),
            TestContext.Current.CancellationToken);

        inside.ShouldBeTrue();
        unitOfWork.HasActiveTransaction.ShouldBeFalse("the unit disposes its transaction on the way out");
    }

    private static Task InsertProbeAsync(IUnitOfWork unitOfWork, Guid id, CancellationToken ct) =>
        unitOfWork.ExecuteRawAsync(
            "INSERT INTO payments.TransactionProbe (Id, Note) VALUES (@Id, @Note)",
            new { Id = id, Note = "written through IUnitOfWork" },
            ct);
}

/// <summary>The command shape the behaviour's constraint requires — nothing more.</summary>
public sealed record ProbeCommand : ICommand<Result>;
