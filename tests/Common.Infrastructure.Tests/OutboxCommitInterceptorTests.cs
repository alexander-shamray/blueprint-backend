using Common.Application;
using Common.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Shouldly;
using Xunit;

namespace Common.Infrastructure.Tests;

/// <summary>The interceptor raises the signal when a staged row is durable and at no other time (ADR-228), read
/// against a real database because the commit is the provider's.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OutboxCommitInterceptorTests(SqlServerFixture sql) : IClassFixture<SqlServerFixture>, IAsyncLifetime
{
    private static readonly MessageTypeMap Types = new([typeof(SampleDomainEvent).Assembly]);

    private static readonly OutboxJson Json = new([]);

    private readonly OutboxSignal _signal = new();

    /// <summary>The outbox table and one other, so a save can stage a row, or write and stage none.</summary>
    private sealed class StagingContext(DbContextOptions<StagingContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<OutboxMessage>(outbox =>
            {
                outbox.HasKey(m => m.Id);
                outbox.Property(m => m.Id).HasDefaultValueSql(OutboxMessage.RandomIdSql);
            });

            modelBuilder.Entity<Remark>();
        }
    }

    private sealed class Remark
    {
        public Guid Id { get; init; }
    }

    public async ValueTask InitializeAsync()
    {
        await using StagingContext db = Context();
        await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private StagingContext Context() =>
        new(
            new DbContextOptionsBuilder<StagingContext>()
                .UseSqlServer(sql.ConnectionStringTo("OutboxCommits"))
                .AddInterceptors(new OutboxCommitInterceptor(_signal))
                .Options);

    private static OutboxMessage Row() =>
        OutboxMessage.Stage(
            new SampleDomainEvent(DateTimeOffset.UnixEpoch, "staged"),
            OutboxLane.Local,
            Guid.CreateVersion7(),
            Types,
            Json);

    private bool Raised => _signal.Raised.IsCompleted;

    [Fact]
    public async Task A_commit_that_staged_a_row_raises_the_signal_and_the_save_before_it_does_not()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using StagingContext db = Context();
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);

        db.Add(Row());
        await db.SaveChangesAsync(ct);

        // Saved and not yet committed: a pass woken here would claim nothing and close the wake until the tick.
        Raised.ShouldBeFalse();

        await tx.CommitAsync(ct);

        Raised.ShouldBeTrue();
    }

    [Fact]
    public void A_synchronous_commit_that_staged_a_row_raises_the_signal()
    {
        using StagingContext db = Context();
        using IDbContextTransaction tx = db.Database.BeginTransaction();

        db.Add(Row());
        db.SaveChanges();
        Raised.ShouldBeFalse();

        tx.Commit();

        Raised.ShouldBeTrue();
    }

    [Fact]
    public async Task A_save_that_staged_a_row_with_no_transaction_open_raises_the_signal()
    {
        await using StagingContext db = Context();

        db.Add(Row());
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Raised.ShouldBeTrue();
    }

    [Fact]
    public void A_synchronous_save_that_staged_a_row_with_no_transaction_open_raises_the_signal()
    {
        using StagingContext db = Context();

        db.Add(Row());
        db.SaveChanges();

        Raised.ShouldBeTrue();
    }

    [Fact]
    public async Task A_rollback_raises_nothing()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using StagingContext db = Context();
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);

        db.Add(Row());
        await db.SaveChangesAsync(ct);
        await tx.RollbackAsync(ct);

        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task A_commit_that_staged_no_row_raises_nothing()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using StagingContext db = Context();
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);

        db.Add(new Remark { Id = Guid.CreateVersion7() });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task A_save_that_staged_no_row_with_no_transaction_open_raises_nothing()
    {
        await using StagingContext db = Context();

        db.Add(new Remark { Id = Guid.CreateVersion7() });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task An_attempt_that_ended_uncommitted_does_not_raise_at_a_later_commit_that_staged_none()
    {
        // §6.3's retry on one context: the first attempt's transaction is disposed, which rolls it back with no
        // rollback call, and the second commits other work.
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using StagingContext db = Context();

        await using (await db.Database.BeginTransactionAsync(ct))
        {
            db.Add(Row());
            await db.SaveChangesAsync(ct);
        }

        db.ChangeTracker.Clear();

        await using IDbContextTransaction retry = await db.Database.BeginTransactionAsync(ct);
        db.Add(new Remark { Id = Guid.CreateVersion7() });
        await db.SaveChangesAsync(ct);
        await retry.CommitAsync(ct);

        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task A_row_another_context_staged_is_not_raised_by_this_contexts_commit()
    {
        // One interceptor serves every context of a host, so what one has staged must not ride another's commit.
        CancellationToken ct = TestContext.Current.CancellationToken;
        OutboxCommitInterceptor shared = new(_signal);
        DbContextOptions<StagingContext> options = new DbContextOptionsBuilder<StagingContext>()
            .UseSqlServer(sql.ConnectionStringTo("OutboxCommits"))
            .AddInterceptors(shared)
            .Options;

        await using StagingContext staging = new(options);
        await using StagingContext other = new(options);
        await using IDbContextTransaction held = await staging.Database.BeginTransactionAsync(ct);
        await using IDbContextTransaction committed = await other.Database.BeginTransactionAsync(ct);

        staging.Add(Row());
        await staging.SaveChangesAsync(ct);
        other.Add(new Remark { Id = Guid.CreateVersion7() });
        await other.SaveChangesAsync(ct);
        await committed.CommitAsync(ct);

        Raised.ShouldBeFalse();
    }

    [Fact]
    public async Task Commits_before_a_pass_takes_the_signal_are_one_request()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        for (int commit = 0; commit < 3; commit++)
        {
            await using StagingContext db = Context();
            await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
            db.Add(Row());
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        Raised.ShouldBeTrue();
        _signal.Take();
        Raised.ShouldBeFalse();
    }
}
