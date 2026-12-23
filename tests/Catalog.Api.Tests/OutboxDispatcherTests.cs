using Catalog.TestSupport;
using Catalog.TestSupport.Outbox;
using Common.Application;
using Common.Contracts;
using Common.Domain;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Shouldly;
using Xunit;

namespace Catalog.Api.Tests;

/// <summary>§9.4's dispatcher, a pass at a time, since <see cref="CatalogApiFactory"/> removes its timer.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OutboxDispatcherTests(ServiceFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_failing_row_does_not_block_healthy_rows()
    {
        await fixture.StageOutboxAsync(
            OutboxRows.Poison(fixture),          // its handler always throws
            OutboxRows.Healthy(fixture),
            OutboxRows.Healthy(fixture));

        (await fixture.ProcessOutboxBatchAsync()).ShouldBe(2);

        IReadOnlyList<OutboxMessage> rows = await fixture.OutboxAsync();

        rows.Count(r => r.ProcessedAt is not null).ShouldBe(2);

        OutboxMessage poison = rows.Single(r => r.ProcessedAt is null);
        poison.Attempts.ShouldBe(1);
        poison.LastError.ShouldNotBeNullOrEmpty();
        OutboxBackoffRule.Violation(poison, attemptsBefore: 0, await fixture.DatabaseNowAsync())
            .ShouldBeNull();     // backed off, not abandoned
    }

    [Fact]
    public async Task A_failure_backs_off_by_the_ladder_and_not_by_the_claims_lease()
    {
        OutboxMessage poison = OutboxRows.Poison(fixture);
        await fixture.StageOutboxAsync(poison);
        await fixture.SetOutboxAttemptsAsync(poison.MessageId, 3);

        (await fixture.ProcessOutboxBatchAsync()).ShouldBe(0);

        OutboxMessage row = (await fixture.OutboxAsync()).Single();
        row.Attempts.ShouldBe(4);
        OutboxBackoffRule.Violation(row, attemptsBefore: 3, await fixture.DatabaseNowAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task A_row_stops_being_claimed_at_the_attempt_cap()
    {
        OutboxMessage poison = OutboxRows.Poison(fixture);
        await fixture.StageOutboxAsync(poison);
        await fixture.SetOutboxAttemptsAsync(poison.MessageId, 9);

        (await fixture.ProcessOutboxBatchAsync()).ShouldBe(0);   // 9 → 10

        // Clears the backoff lease, so the second pass is blocked by the attempt cap alone.
        await fixture.ExpireOutboxLeasesAsync();

        (await fixture.ProcessOutboxBatchAsync()).ShouldBe(0);

        OutboxMessage row = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        row.Attempts.ShouldBe(10);                // not 11 — never re-claimed
        row.ProcessedAt.ShouldBeNull();           // visible to the §13.6 alert
    }

    [Fact]
    public async Task A_domain_event_on_the_broker_lane_is_never_published()
    {
        // §5.5's rule at the last place able to enforce it; Stage refuses this pairing, so the row is repointed.
        OutboxMessage row = OutboxRows.Healthy(fixture);
        await fixture.StageOutboxAsync(row);
        await fixture.SetOutboxLaneAsync(row.MessageId, OutboxLane.Broker);

        await fixture.ProcessOutboxBatchAsync();

        OutboxMessage failed = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        failed.ProcessedAt.ShouldBeNull();
        failed.LastError.ShouldNotBeNull().ShouldContain(nameof(IIntegrationEvent));
    }

    [Fact]
    public async Task An_integration_event_on_the_local_lane_never_reaches_a_projection()
    {
        // The mirror: ProjectionInvoker is unconstrained, so without the guard a contract would be marked processed.
        OutboxMessage row = OutboxRows.Broker(fixture, Guid.CreateVersion7());
        await fixture.StageOutboxAsync(row);
        await fixture.SetOutboxLaneAsync(row.MessageId, OutboxLane.Local);

        await fixture.ProcessOutboxBatchAsync();

        OutboxMessage failed = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        failed.ProcessedAt.ShouldBeNull();
        failed.LastError.ShouldNotBeNull().ShouldContain(nameof(IDomainEvent));
    }

    [Fact]
    public async Task A_local_row_with_no_registered_handler_fails_loudly()
    {
        // A projection that never runs would otherwise leave every dashboard green.
        await fixture.StageOutboxAsync(OutboxRows.Unhandled(fixture));

        await fixture.ProcessOutboxBatchAsync();

        OutboxMessage row = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        row.ProcessedAt.ShouldBeNull();           // not silently completed
        row.LastError.ShouldNotBeNull().ShouldContain("IProjectionHandler");
    }

    [Fact]
    public async Task A_row_still_being_delivered_is_not_claimed_by_a_second_pass()
    {
        // The lease, observed while held, which takes two overlapping passes: UPDLOCK, READPAST and LockedUntil
        // are what stop two replicas delivering one row.
        DeliveryGate.Close();
        try
        {
            await fixture.StageOutboxAsync(OutboxRows.Blocking(fixture));

            Task<int> inFlight = fixture.ProcessOutboxBatchAsync();
            await DeliveryGate.Entered.Task.WaitAsync(
                TimeSpan.FromSeconds(30),
                TestContext.Current.CancellationToken);

            // The row is claimed and its delivery has not finished.
            // Bounded: a lease that lets this pass claim the row too blocks it on the closed gate, and the finally
            // below opens that gate, so the regression fails here and not at the job's timeout.
            Task<int> concurrent = fixture.ProcessOutboxBatchAsync();
            (await concurrent.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).ShouldBe(
                0,
                "a leased row must be invisible to a concurrent pass");

            DeliveryGate.Open();
            (await inFlight).ShouldBe(1);
        }
        finally
        {
            // Opened whatever happened, so a failure here cannot hang the
            // rest of the collection on a gate nobody closes.
            DeliveryGate.Open();
        }

        (await fixture.OutboxAsync()).ShouldHaveSingleItem().ProcessedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_pass_whose_lease_lapsed_leaves_the_reclaimers_lease_and_error_alone()
    {
        // A delivery outlasting LeaseSeconds, stood in for by leasing the row afresh while the first pass is still
        // inside its handler, as a second replica's claim would; the first pass's failure must then match no row.
        DeliveryGate.Close();
        try
        {
            OutboxMessage row = OutboxRows.BlockingPoison(fixture);
            await fixture.StageOutboxAsync(row);

            Task<int> lapsed = fixture.ProcessOutboxBatchAsync();
            await DeliveryGate.Entered.Task.WaitAsync(
                TimeSpan.FromSeconds(30),
                TestContext.Current.CancellationToken);

            // A second past a claim's lease, or one tick of the server's clock could make it the first pass's own.
            DateTimeOffset reclaimed =
                (await fixture.DatabaseNowAsync()).AddSeconds(OutboxDispatcher.LeaseSeconds + 1);
            await fixture.SetOutboxLeaseAsync(row.MessageId, reclaimed);

            DeliveryGate.Open();
            (await lapsed).ShouldBe(0);

            OutboxMessage after = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
            after.LockedUntil.ShouldBe(reclaimed);
            after.LastError.ShouldBeNull();
        }
        finally
        {
            // Opened whatever happened, as the test above does.
            DeliveryGate.Open();
        }
    }

    [Fact]
    public async Task A_broker_row_is_published_and_completed()
    {
        // The Broker half of DeliverAsync against the fixture's real broker, asserted by the row's completion.
        await fixture.StageOutboxAsync(OutboxRows.Broker(fixture, Guid.CreateVersion7()));

        (await fixture.ProcessOutboxBatchAsync()).ShouldBe(1);

        OutboxMessage row = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        row.Lane.ShouldBe(OutboxLane.Broker);
        row.ProcessedAt.ShouldNotBeNull();
        row.LastError.ShouldBeNull();
    }

    [Fact]
    public async Task A_processed_row_is_never_claimed_again()
    {
        await fixture.StageOutboxAsync(OutboxRows.Healthy(fixture));

        (await fixture.ProcessOutboxBatchAsync()).ShouldBe(1);

        // A processed row is never delivered again, since nothing else would ever stop it.
        (await fixture.ProcessOutboxBatchAsync()).ShouldBe(0);
    }

    // An identity fills the key at one end, where every insert, claim and completion met (ADR-180).
    [Fact]
    public async Task The_outbox_key_is_drawn_at_random_rather_than_counted() =>
        (await fixture.OutboxKeyGenerationAsync()).ShouldBe("0:(CONVERT([bigint],Crypt_Gen_Random((8))))");

    // Keyed on OccurredAt alone, the claim index fills at one end as an identity does (ADR-180).
    [Fact]
    public async Task The_claim_index_is_led_by_the_bucket_and_then_the_age() =>
        (await fixture.OutboxClaimIndexKeyAsync())
            .ShouldBe($"{OutboxMessage.ClaimBucketColumn},{nameof(OutboxMessage.OccurredAt)}");
}
