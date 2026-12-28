using System.Data.Common;
using System.Diagnostics.Metrics;
using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Application.Privacy.ErasePersonalData;
using Notifications.Application.Records;
using Notifications.Application.Rendering;
using Notifications.Infrastructure.Persistence;
using Notifications.Infrastructure.Push;
using Notifications.TestSupport;
using Shouldly;
using Xunit;

namespace Notifications.Worker.Tests;

/// <summary>The erasure fences the records' and contacts' ranges; a late event ends its own order only.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class NotificationsErasureFenceTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);
    private static readonly DateTimeOffset At = new(2026, 10, 2, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _subject = Guid.CreateVersion7();

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await fixture.ExecuteAsync("DELETE FROM notifications.PersonalDataErasures;");
    }

    public async ValueTask DisposeAsync() =>
        await fixture.ExecuteAsync("DELETE FROM notifications.PersonalDataErasures;");

    [Fact]
    public async Task An_intake_waits_for_an_erasure_that_found_nothing_and_is_then_ended_by_its_audit_row()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid order = Guid.CreateVersion7();
        await using ErasureAtItsAudit erasure = await ErasureAtItsAudit.OpenAsync(fixture, _subject, ct);

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        Task intake = scope.ServiceProvider
            .GetServices<IIntegrationEventHandler<OrderPlaced>>()
            .Single()
            .HandleAsync(OrderEvents.Placed(order, _subject, At), ct);

        await Should.ThrowAsync<TimeoutException>(() => intake.WaitAsync(Wait, ct));

        await erasure.FinishAsync(ct);
        await intake.WaitAsync(ServiceFixture.StepDeadline, ct);

        (await fixture.OrderRecordAsync(order)).ShouldBeNull("the intake waited, then found the audit row");
        (await fixture.NotificationsAsync(order)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Another_customers_order_record_is_not_held_by_an_erasure()
    {
        // The erasure's held read seeks its subject on CustomerId's index; a scan would hold every customer's row.
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid order = Guid.CreateVersion7();

        await using (AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider
                .GetServices<IIntegrationEventHandler<OrderPlaced>>()
                .Single()
                .HandleAsync(OrderEvents.Placed(order, Guid.CreateVersion7(), At), ct);
        }

        (await fixture.OrderRecordAsync(order)).ShouldNotBeNull("an update matching no row would wait on nothing");
        await using ErasureAtItsAudit erasure = await ErasureAtItsAudit.OpenAsync(fixture, _subject, ct);

        await fixture
            .ExecuteAsync("UPDATE notifications.OrderRecords SET CancelReason = N'probe' WHERE OrderId = {0}", order)
            .WaitAsync(Wait, ct);
        (await fixture.ScalarAsync<string>(
            "SELECT Value = CancelReason FROM notifications.OrderRecords WHERE OrderId = {0}",
            order)).ShouldBe("probe");

        await erasure.FinishAsync(ct);
    }

    [Fact]
    public async Task The_erasures_first_statement_holds_the_subjects_own_records()
    {
        // The later statements delete the records, but a change committed before they run would stage a notice whose
        // erased check comes before the audit row; the seek on CustomerId's index alone leaves the row free.
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid order = Guid.CreateVersion7();

        await using (AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider
                .GetServices<IIntegrationEventHandler<OrderPlaced>>()
                .Single()
                .HandleAsync(OrderEvents.Placed(order, _subject, At), ct);
        }

        (await fixture.OrderRecordAsync(order)).ShouldNotBeNull("an update matching no row would wait on nothing");

        await using NotificationsDbContext db = new(
            new DbContextOptionsBuilder<NotificationsDbContext>().UseSqlServer(fixture.ConnectionString).Options);
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        SqlNotificationsPersonalDataStore store = new(
            db,
            new PushMetrics(fixture.Factory.Services.GetRequiredService<IMeterFactory>()));
        await store.DeleteWaitingNoticesAsync(_subject, Guid.CreateVersion7(), ct);

        Task change = fixture.ExecuteAsync(
            "UPDATE notifications.OrderRecords SET CancelReason = N'probe' WHERE OrderId = {0}",
            order);

        await Should.ThrowAsync<TimeoutException>(() => change.WaitAsync(Wait, ct));

        await transaction.RollbackAsync(ct);
        await change.WaitAsync(ServiceFixture.StepDeadline, ct);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_first_statement_holds_an_accepted_notice_so_no_fallback_makes_it_pending_again(bool ending)
    {
        // Handed on between the delete of the waiting notices and the anonymising of the ended ones, it met neither.
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid order = Guid.CreateVersion7();
        Guid bystandersOrder = Guid.CreateVersion7();
        await fixture.OrderAsync(order, _subject);
        await fixture.OrderAsync(bystandersOrder, Guid.CreateVersion7());
        Notification held = await fixture.PendingAsync(TemplateKeys.OrderPlaced, order);
        Notification free = await fixture.PendingAsync(TemplateKeys.OrderPlaced, bystandersOrder);
        await StatusAsync(held, "Accepted");
        await StatusAsync(free, "Accepted");

        await using NotificationsDbContext db = new(
            new DbContextOptionsBuilder<NotificationsDbContext>().UseSqlServer(fixture.ConnectionString).Options);
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        SqlNotificationsPersonalDataStore store = new(
            db,
            new PushMetrics(fixture.Factory.Services.GetRequiredService<IMeterFactory>()));

        if (ending)
            await store.DeleteWaitingOrderNoticesAsync(_subject, order, ct);
        else
            await store.DeleteWaitingNoticesAsync(_subject, Guid.CreateVersion7(), ct);

        await StatusAsync(free, "Pending").WaitAsync(ServiceFixture.StepDeadline, ct);
        Task fallback = StatusAsync(held, "Pending");
        await Should.ThrowAsync<TimeoutException>(() => fallback.WaitAsync(Wait, ct));

        await transaction.RollbackAsync(ct);
        await fallback.WaitAsync(ServiceFixture.StepDeadline, ct);
    }

    private Task StatusAsync(Notification notice, string status) =>
        fixture.ExecuteAsync(
            "UPDATE notifications.NotificationLog SET Status = {0} WHERE NotificationId = {1}",
            status,
            notice.NotificationId);

    [Fact]
    public async Task An_intake_that_changes_nothing_on_the_subjects_record_waits_for_the_erasures_first_statement()
    {
        // A confirmation at the placement's instant leaves the record as it was, so no update would make it wait.
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid order = Guid.CreateVersion7();

        await using (AsyncServiceScope placing = fixture.Factory.Services.CreateAsyncScope())
        {
            await placing.ServiceProvider
                .GetServices<IIntegrationEventHandler<OrderPlaced>>()
                .Single()
                .HandleAsync(OrderEvents.Placed(order, _subject, At), ct);
        }

        int staged = (await fixture.NotificationsAsync(order)).Count;

        await using NotificationsDbContext db = new(
            new DbContextOptionsBuilder<NotificationsDbContext>().UseSqlServer(fixture.ConnectionString).Options);
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        SqlNotificationsPersonalDataStore store = new(
            db,
            new PushMetrics(fixture.Factory.Services.GetRequiredService<IMeterFactory>()));
        await store.DeleteWaitingNoticesAsync(_subject, Guid.CreateVersion7(), ct);

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        Task intake = scope.ServiceProvider
            .GetServices<IIntegrationEventHandler<OrderConfirmed>>()
            .Single()
            .HandleAsync(OrderEvents.Confirmed(order, _subject, At), ct);

        await Should.ThrowAsync<TimeoutException>(() => intake.WaitAsync(Wait, ct));

        await transaction.RollbackAsync(ct);
        await intake.WaitAsync(ServiceFixture.StepDeadline, ct);
        (await fixture.NotificationsAsync(order)).Count.ShouldBeGreaterThan(staged, "the intake staged its notice");
    }

    [Fact]
    public async Task An_intake_whose_record_appears_while_it_waits_for_the_range_is_refused_for_its_retry()
    {
        // Ids that sort first and in this order, so the subject's range stops at the neighbour's record and the other
        // customer's insert lands beyond it, unheld; the record appears under that customer while the subject waits.
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid subject = new("00000000-0000-0000-0000-000000000010");
        Guid neighbour = new("00000000-0000-0000-0000-000000000020");
        Guid other = new("00000000-0000-0000-0000-000000000030");
        Guid order = Guid.CreateVersion7();
        await HandleAsync(OrderEvents.Placed(Guid.CreateVersion7(), neighbour, At), ct);

        await using NotificationsDbContext db = new(
            new DbContextOptionsBuilder<NotificationsDbContext>().UseSqlServer(fixture.ConnectionString).Options);
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        SqlNotificationsPersonalDataStore store = new(
            db,
            new PushMetrics(fixture.Factory.Services.GetRequiredService<IMeterFactory>()));
        await store.DeleteWaitingNoticesAsync(subject, Guid.CreateVersion7(), ct);

        Task intake = HandleAsync(OrderEvents.Placed(order, subject, At), ct);
        await Should.ThrowAsync<TimeoutException>(() => intake.WaitAsync(Wait, ct));

        await HandleAsync(OrderEvents.Placed(order, other, At), ct).WaitAsync(ServiceFixture.StepDeadline, ct);
        await transaction.RollbackAsync(ct);

        (await Should.ThrowAsync<InvalidOperationException>(() => intake.WaitAsync(ServiceFixture.StepDeadline, ct)))
            .Message.ShouldContain("the retry reads it held");
    }

    private async Task HandleAsync(OrderPlaced placed, CancellationToken ct)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider
            .GetServices<IIntegrationEventHandler<OrderPlaced>>()
            .Single()
            .HandleAsync(placed, ct);
    }

    [Fact]
    public async Task A_redelivered_intake_waits_for_an_ended_orders_key_before_reading_its_notice()
    {
        // Ending the order deletes the event's notice; a redelivery holding the key first would read that notice and
        // wait, while the ending's record delete waited on the key: a deadlock.
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid order = Guid.CreateVersion7();
        OrderPlaced placed = OrderEvents.Placed(order, _subject, At);
        await HandleAsync(placed, ct);

        await using NotificationsDbContext db = new(
            new DbContextOptionsBuilder<NotificationsDbContext>().UseSqlServer(fixture.ConnectionString).Options);
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        SqlNotificationsPersonalDataStore store = new(
            db,
            new PushMetrics(fixture.Factory.Services.GetRequiredService<IMeterFactory>()));
        await store.DeleteWaitingOrderNoticesAsync(_subject, order, ct);

        Task redelivery = HandleAsync(placed, ct);
        await Should.ThrowAsync<TimeoutException>(() => redelivery.WaitAsync(Wait, ct));

        await store.AnonymiseEndedOrderNoticesAsync(order, ct).WaitAsync(ServiceFixture.StepDeadline, ct);
        await store.DeleteOrderRecordAsync(_subject, order, ct).WaitAsync(ServiceFixture.StepDeadline, ct);
        await transaction.RollbackAsync(ct);

        await redelivery.WaitAsync(ServiceFixture.StepDeadline, ct);
    }

    [Fact]
    public async Task An_ended_order_and_its_subjects_erasure_take_the_range_before_the_key()
    {
        // The ending held the key while a reissued erasure held the range and waited on it, then needed the range's
        // entry for its record delete: a deadlock the erasure lost.
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid order = Guid.CreateVersion7();
        await HandleAsync(OrderEvents.Placed(order, _subject, At), ct);

        await using NotificationsDbContext ending = new(
            new DbContextOptionsBuilder<NotificationsDbContext>().UseSqlServer(fixture.ConnectionString).Options);
        await using IDbContextTransaction endingTransaction = await ending.Database.BeginTransactionAsync(ct);
        SqlNotificationsPersonalDataStore endingStore = new(
            ending,
            new PushMetrics(fixture.Factory.Services.GetRequiredService<IMeterFactory>()));
        await endingStore.DeleteWaitingOrderNoticesAsync(_subject, order, ct);

        await using NotificationsDbContext erasing = new(
            new DbContextOptionsBuilder<NotificationsDbContext>().UseSqlServer(fixture.ConnectionString).Options);
        await using IDbContextTransaction erasingTransaction = await erasing.Database.BeginTransactionAsync(ct);
        SqlNotificationsPersonalDataStore erasingStore = new(
            erasing,
            new PushMetrics(fixture.Factory.Services.GetRequiredService<IMeterFactory>()));
        Task erasure = erasingStore.DeleteWaitingNoticesAsync(_subject, Guid.CreateVersion7(), ct);
        await Should.ThrowAsync<TimeoutException>(() => erasure.WaitAsync(Wait, ct));

        await endingStore.DeleteOrderRecordAsync(_subject, order, ct).WaitAsync(ServiceFixture.StepDeadline, ct);
        await endingTransaction.RollbackAsync(ct);

        await erasure.WaitAsync(ServiceFixture.StepDeadline, ct);
        await erasingTransaction.RollbackAsync(ct);
    }

    [Fact]
    public async Task A_contact_save_waits_for_an_erasure_that_found_no_contact()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ErasureAtItsAudit erasure = await ErasureAtItsAudit.OpenAsync(fixture, _subject, ct);

        Task save = fixture.StageContactAsync(_subject, "someone@example.test", "en", TimeSpan.Zero);

        await Should.ThrowAsync<TimeoutException>(() => save.WaitAsync(Wait, ct));

        await erasure.FinishAsync(ct);
        await save.WaitAsync(ServiceFixture.StepDeadline, ct);
    }

    [Theory]
    [InlineData("Placed")]
    [InlineData("Confirmed")]
    [InlineData("Cancelled")]
    public async Task A_late_event_for_an_order_placed_before_the_erasure_leaves_the_orders_placed_after_it(string name)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid before = Guid.CreateVersion7();
        Guid after = Guid.CreateVersion7();
        Guid request = await ErasedSubjectIntakeTests.RecordErasureAsync(fixture, _subject, At.AddDays(-1));

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;
        await services.GetServices<IIntegrationEventHandler<OrderPlaced>>().Single()
            .HandleAsync(OrderEvents.Placed(after, _subject, At, [request]), ct);

        switch (name)
        {
            case "Placed":
                await services.GetServices<IIntegrationEventHandler<OrderPlaced>>().Single()
                    .HandleAsync(OrderEvents.Placed(before, _subject, At), ct);
                break;
            case "Confirmed":
                await services.GetServices<IIntegrationEventHandler<OrderConfirmed>>().Single()
                    .HandleAsync(OrderEvents.Confirmed(before, _subject, At), ct);
                break;
            default:
                await services.GetServices<IIntegrationEventHandler<OrderCancelled>>().Single()
                    .HandleAsync(OrderEvents.Cancelled(before, _subject, At, CancelReasons.OutOfStock, null), ct);
                break;
        }

        (await fixture.OrderRecordAsync(before)).ShouldBeNull("the late event's own order is ended");
        (await fixture.NotificationsAsync(before)).ShouldBeEmpty();
        (await fixture.OrderRecordAsync(after)).ShouldNotBeNull("placed after the erasure, so ADR-099 keeps it");
        (await fixture.NotificationsAsync(after)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task An_intake_creating_the_subjects_record_waits_before_its_notice_and_the_erasure_runs_through()
    {
        // Its notice taken before the record's insert met the range, the erasure's next scan waited on it: a deadlock.
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid order = Guid.CreateVersion7();
        Guid request = Guid.CreateVersion7();

        await using NotificationsDbContext db = new(
            new DbContextOptionsBuilder<NotificationsDbContext>().UseSqlServer(fixture.ConnectionString).Options);
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        SqlNotificationsPersonalDataStore store = new(
            db,
            new PushMetrics(fixture.Factory.Services.GetRequiredService<IMeterFactory>()));
        await store.DeleteWaitingNoticesAsync(_subject, request, ct);

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        Task intake = scope.ServiceProvider
            .GetServices<IIntegrationEventHandler<OrderPlaced>>()
            .Single()
            .HandleAsync(OrderEvents.Placed(order, _subject, At), ct);

        await Should.ThrowAsync<TimeoutException>(() => intake.WaitAsync(Wait, ct));

        await store.AnonymiseEndedNoticesAsync(_subject, request, ct).WaitAsync(ServiceFixture.StepDeadline, ct);
        await store.DeleteOrderRecordsAsync(_subject, request, ct).WaitAsync(ServiceFixture.StepDeadline, ct);
        await transaction.RollbackAsync(ct);

        await intake.WaitAsync(ServiceFixture.StepDeadline, ct);
        (await fixture.OrderRecordAsync(order)).ShouldNotBeNull("the erasure rolled back, so the record stands");
    }

    /// <summary>The erasure's statements in an open transaction, held at its audit INSERT.</summary>
    private sealed class ErasureAtItsAudit : IAsyncDisposable
    {
        private readonly NotificationsDbContext _db;
        private readonly IDbContextTransaction _transaction;
        private readonly PauseBeforeAudit _pause;
        private readonly Task _saving;

        private ErasureAtItsAudit(
            NotificationsDbContext db,
            IDbContextTransaction transaction,
            PauseBeforeAudit pause,
            Task saving)
        {
            _db = db;
            _transaction = transaction;
            _pause = pause;
            _saving = saving;
        }

        public static async Task<ErasureAtItsAudit> OpenAsync(
            ServiceFixture fixture,
            Guid subject,
            CancellationToken ct)
        {
            PauseBeforeAudit pause = new();
            NotificationsDbContext db = new(
                new DbContextOptionsBuilder<NotificationsDbContext>()
                    .UseSqlServer(fixture.ConnectionString)
                    .AddInterceptors(pause)
                    .Options);
            IDbContextTransaction? transaction = null;
            Task saving = Task.CompletedTask;

            try
            {
                transaction = await db.Database.BeginTransactionAsync(ct);

                ErasePersonalDataHandler handler = new(
                    new SqlNotificationsPersonalDataStore(
                        db,
                        new PushMetrics(fixture.Factory.Services.GetRequiredService<IMeterFactory>())),
                    new PersonalDataErasureRepository(db),
                    TimeProvider.System);

                await handler.HandleAsync(new ErasePersonalDataCommand(Guid.CreateVersion7(), subject), ct);
                saving = db.SaveChangesAsync(ct);
                (await pause.Reached.Task.WaitAsync(ServiceFixture.StepDeadline, ct))
                    .ShouldBeTrue("the erasure has run its deletes and not yet written its audit row");

                return new ErasureAtItsAudit(db, transaction, pause, saving);
            }
            catch
            {
                // Else the open transaction keeps the erasure's locks while the collection resets.
                await CloseAsync(pause, saving, transaction, db);
                throw;
            }
        }

        public async Task FinishAsync(CancellationToken ct)
        {
            _pause.Release.TrySetResult();
            await _saving;
            await _transaction.CommitAsync(ct);
        }

        public async ValueTask DisposeAsync() => await CloseAsync(_pause, _saving, _transaction, _db);

        /// <summary>Lets a parked save finish, bounded, so the context is not disposed under it.</summary>
        private static async Task CloseAsync(
            PauseBeforeAudit pause,
            Task saving,
            IDbContextTransaction? transaction,
            NotificationsDbContext db)
        {
            pause.Release.TrySetResult();
            await saving.WaitAsync(ServiceFixture.StepDeadline).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            if (transaction is not null)
                await transaction.DisposeAsync();

            await db.DisposeAsync();
        }
    }

    private sealed class PauseBeforeAudit : DbCommandInterceptor
    {
        public TaskCompletionSource<bool> Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            const string Audit = "INSERT INTO [notifications].[PersonalDataErasures]";
            if (command.CommandText.Contains(Audit, StringComparison.Ordinal))
            {
                Reached.TrySetResult(true);
                await Release.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }
}
