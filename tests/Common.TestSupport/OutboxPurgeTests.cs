using Common.Application;
using Common.Infrastructure.Idempotency;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;
using static Common.TestSupport.PurgeRows;

namespace Common.TestSupport;

/// <summary>§9.4's outbox purge, driven a pass at a time against the real table.</summary>
/// <remarks>Each service with an outbox derives one in its own collection (ADR-265).</remarks>
public abstract class OutboxPurgeTests<TFactory, TEntryPoint, TDbContext>(
    ServiceFixture<TFactory, TEntryPoint, TDbContext> fixture) : IAsyncLifetime
    where TFactory : WebApplicationFactory<TEntryPoint>
    where TEntryPoint : class
    where TDbContext : DbContext
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_processed_outbox_row_past_the_window_is_deleted()
    {
        await StageProcessedAsync(LongAgo);

        (await fixture.PurgeRetentionAsync()).Outbox.ShouldBe(1);

        (await fixture.OutboxAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_abandoned_outbox_row_survives_however_old_it_is()
    {
        // ProcessedAt IS NOT NULL is load-bearing (§9.4): an abandoned row is what §13.6's alert surfaces.
        // Old by OccurredAt, the one measure an age-alone purge could use, since ProcessedAt is null here.
        OutboxMessage abandoned = OutboxRow(LongAgo);
        await fixture.StageOutboxAsync(abandoned);
        await fixture.SetOutboxAttemptsAsync(abandoned.MessageId, 10);

        (await fixture.PurgeRetentionAsync()).Outbox.ShouldBe(0);

        OutboxMessage survivor = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        survivor.MessageId.ShouldBe(abandoned.MessageId);
        survivor.ProcessedAt.ShouldBeNull();
    }

    [Fact]
    public async Task A_processed_outbox_row_inside_the_window_survives()
    {
        // Processed rows are kept for a few days (§9.4), so the window is read as well as the null check.
        await StageProcessedAsync(Recently);

        (await fixture.PurgeRetentionAsync()).Outbox.ShouldBe(0);

        (await fixture.OutboxAsync()).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_skewed_clock_purges_the_outbox()
    {
        // The outbox's cutoff reads the registered clock, as the inbox's does and the marker's does not (ADR-038).
        TimeSpan window = IdempotencyRetention.MarkerFloor;
        Guid messageId = await StageProcessedAsync(DateTimeOffset.UtcNow);

        await fixture.PurgeWithSkewedClockAsync(new RetentionPolicy { OutboxWindow = window }, window * 2);

        // By id, not the pass's count: the skewed cutoff also takes any row written since the reset.
        (await fixture.OutboxAsync()).ShouldNotContain(
            staged => staged.MessageId == messageId,
            "the outbox cutoff is subtracted from the registered clock, which is two windows ahead");
    }

    [Fact]
    public async Task An_outbox_backlog_drains_over_batches_and_stops_at_the_ceiling()
    {
        // A policy of its own: five rows in batches of two show both edges.
        for (int row = 0; row < 5; row++)
            await StageProcessedAsync(LongAgo);

        RetentionPolicy twoAtATime = new() { BatchSize = 2, MaxBatchesPerPass = 2 };

        // Four of five: two batches of two, then the ceiling.
        (await fixture.PurgeWithAsync(twoAtATime)).Outbox.ShouldBe(4);
        (await fixture.OutboxAsync()).Count.ShouldBe(1);

        // The next pass takes the remainder and stops short of its ceiling, on the partial batch.
        (await fixture.PurgeWithAsync(twoAtATime)).Outbox.ShouldBe(1);
        (await fixture.OutboxAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_pass_purges_the_outbox_the_inbox_and_the_markers()
    {
        // §9.5 runs the three purges from one hosted service.
        await StageProcessedAsync(LongAgo);
        await fixture.StageInboxAsync(new InboxMessage(Guid.CreateVersion7(), Endpoint, LongAgo));
        await fixture.StageIdempotencyMarkersAsync(new IdempotencyMarker(Key(), LongAgo));

        (await fixture.PurgeRetentionAsync()).ShouldBe((Outbox: 1, Inbox: 1, Idempotency: 1));
    }

    private async Task<Guid> StageProcessedAsync(DateTimeOffset processedAt)
    {
        OutboxMessage row = OutboxRow(processedAt);
        await fixture.StageOutboxAsync(row);
        await fixture.SetOutboxProcessedAtAsync(row.MessageId, processedAt);

        return row.MessageId;
    }
}
