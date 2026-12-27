using Common.Application;
using Common.Domain;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Ordering.TestSupport;
using Ordering.TestSupport.Outbox;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>§9.4's dispatcher while the broker takes no message, as one in a memory alarm does.</summary>
/// <remarks>The hold stands for the broker: each send waits, deaf to its token, until the test releases it, and the
/// deadline is <see cref="HeldClock.Tick"/>'s.</remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class OutboxBlockedBrokerTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    private static readonly DateTimeOffset Raised = new(2026, 8, 11, 0, 0, 0, TimeSpan.Zero);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private IBus Bus => fixture.Factory.Services.GetRequiredService<IBus>();

    private OutboxDispatcher DispatcherOn(HeldClock clock) =>
        ActivatorUtilities.CreateInstance<OutboxDispatcher>(fixture.Factory.Services, clock);

    private OutboxMessage[] BrokerRows(int count) =>
        [.. Enumerable.Range(0, count).Select(_ => OutboxRows.Broker(fixture, Guid.CreateVersion7()))];

    private static Task HeldAsync(PublishHold hold) =>
        hold.Full.Task.WaitAsync(Budget, TestContext.Current.CancellationToken);

    /// <summary>Reads the rows until they are as asked, running <paramref name="between"/> before each wait; the
    /// budget's cancellation is the failure.</summary>
    private async Task UntilAsync(Func<IReadOnlyList<OutboxMessage>, bool> reached, Action? between = null)
    {
        using CancellationTokenSource bound =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        bound.CancelAfter(Budget);

        while (!reached(await fixture.OutboxAsync()))
        {
            between?.Invoke();
            await Task.Delay(TimeSpan.FromMilliseconds(20), bound.Token);
        }
    }

    [Fact]
    public async Task A_blocked_publish_ends_the_pass_and_its_rows_come_back_uncharged()
    {
        int broker = OutboxDispatcher.BrokerConcurrency * 2;
        OutboxMessage[] rows = BrokerRows(broker);
        await fixture.StageOutboxAsync([.. rows, OutboxRows.Healthy(fixture)]);

        // One attempt from the cap, where a charged block would abandon it.
        await fixture.SetOutboxAttemptsAsync(rows[0].MessageId, OutboxDispatcher.MaxAttempts - 1);

        HeldClock clock = new();
        using OutboxDispatcher dispatcher = DispatcherOn(clock);
        PublishHold hold = new(OutboxDispatcher.BrokerConcurrency);
        using ConnectHandle observing = Bus.ConnectPublishObserver(hold);

        try
        {
            Task<int> pass = dispatcher.ProcessBatchAsync(TestContext.Current.CancellationToken);
            await HeldAsync(hold);
            clock.Tick();

            (await pass.WaitAsync(Budget, TestContext.Current.CancellationToken)).ShouldBe(1, "the Local row alone");
            hold.Started.ShouldBe(OutboxDispatcher.BrokerConcurrency, "the rest are not tried once one is blocked");
        }
        finally
        {
            hold.Release();
        }

        DateTimeOffset now = await fixture.DatabaseNowAsync();
        IReadOnlyList<OutboxMessage> after = await fixture.OutboxAsync();
        List<OutboxMessage> back = [.. after.Where(r => r.Lane == OutboxLane.Broker)];

        after.Single(r => r.Lane == OutboxLane.Local).ProcessedAt.ShouldNotBeNull();
        back.Count.ShouldBe(broker);
        back.ShouldAllBe(r => r.ProcessedAt == null);
        back.ShouldAllBe(r => r.LastError!.Contains(nameof(BrokerBlockedException)));
        back.ShouldAllBe(r => r.LockedUntil <= now.AddSeconds(OutboxDispatcher.BrokerPauseSeconds));
        back.Single(r => r.MessageId == rows[0].MessageId).Attempts.ShouldBe(OutboxDispatcher.MaxAttempts - 1);
        back.Where(r => r.MessageId != rows[0].MessageId).ShouldAllBe(r => r.Attempts == 0);

        await fixture.ExpireOutboxLeasesAsync();
        (await fixture.ProcessOutboxBatchAsync()).ShouldBe(broker, "the broker takes them again");
    }

    [Fact]
    public async Task A_blocked_backlog_wider_than_a_claim_does_not_keep_local_rows_from_theirs()
    {
        // Older than the Local row and over two claims wide, so claims of both lanes would try the broker again
        // before reaching it.
        CancellationToken ct = TestContext.Current.CancellationToken;
        OutboxMessage local = OutboxRows.Healthy(fixture);
        await fixture.StageOutboxAsync([.. BrokerRows((OutboxDispatcher.ClaimBatchSize * 2) + 1), local]);
        await fixture.ExecuteAsync(
            "UPDATE ordering.OutboxMessages SET OccurredAt = DATEADD(hour, 1, OccurredAt) WHERE MessageId = {0};",
            local.MessageId);

        HeldClock clock = new();
        using OutboxDispatcher dispatcher = DispatcherOn(clock);
        PublishHold hold = new(OutboxDispatcher.BrokerConcurrency);
        using ConnectHandle observing = Bus.ConnectPublishObserver(hold);
        await dispatcher.StartAsync(ct);

        try
        {
            clock.Tick();
            await HeldAsync(hold);

            // Each tick is both the held sends' deadline and the loop's next pass.
            await UntilAsync(rows => rows.Single(r => r.Lane == OutboxLane.Local).ProcessedAt is not null, clock.Tick);
            hold.Started.ShouldBe(OutboxDispatcher.BrokerConcurrency, "the pause claims no Broker row");

            // The pause over and the broker back, the next pass claims both lanes again.
            hold.Release();
            await fixture.ExpireOutboxLeasesAsync();
            clock.Advance(TimeSpan.FromSeconds(OutboxDispatcher.BrokerPauseSeconds));

            // Once only, as another tick would end a healthy send's deadline; a full claim starts the next itself.
            clock.Tick();
            await UntilAsync(rows => rows.All(r => r.ProcessedAt is not null));
        }
        finally
        {
            hold.Release();
            await dispatcher.StopAsync(ct);
        }
    }

    public static TheoryData<IDomainEvent> Senders => new()
    {
        new OrderAmendmentProposedDomainEvent(
            OrderId.New(),
            new ProposalId(Guid.CreateVersion7()),
            Money.Of(24m, "EUR"),
            Money.Of(21.50m, "EUR"),
            [],
            Raised.AddYears(10),
            Raised),
        new OrderAmendmentAcceptedDomainEvent(
            OrderId.New(),
            new ProposalId(Guid.CreateVersion7()),
            Money.Of(24m, "EUR"),
            Raised,
            new Supplement(1, Money.Of(2.50m, "EUR"), Raised.AddYears(10)))
    };

    [Theory]
    [MemberData(nameof(Senders))]
    public async Task A_local_row_that_sends_is_handed_back_as_a_broker_row_is(IDomainEvent sender)
    {
        await fixture.StageOutboxAsync(
            OutboxMessage.Stage(
                sender,
                OutboxLane.Local,
                Guid.CreateVersion7(),
                fixture.MessageTypes,
                fixture.OutboxJson));

        HeldClock clock = new();
        using OutboxDispatcher dispatcher = DispatcherOn(clock);
        PublishHold hold = new(1);
        using ConnectHandle observing = Bus.ConnectSendObserver(hold);

        try
        {
            Task<int> pass = dispatcher.ProcessBatchAsync(TestContext.Current.CancellationToken);
            await HeldAsync(hold);
            clock.Tick();

            (await pass.WaitAsync(Budget, TestContext.Current.CancellationToken)).ShouldBe(0);
        }
        finally
        {
            hold.Release();
        }

        OutboxMessage row = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        row.Attempts.ShouldBe(0);
        row.LastError.ShouldNotBeNull().ShouldContain(nameof(BrokerBlockedException));
    }

    [Fact]
    public async Task A_stop_while_the_broker_blocks_ends_the_pass_without_its_deadline()
    {
        using CancellationTokenSource stop =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await fixture.StageOutboxAsync(BrokerRows(1));

        using OutboxDispatcher dispatcher = DispatcherOn(new HeldClock());
        PublishHold hold = new(1);
        using ConnectHandle observing = Bus.ConnectPublishObserver(hold);

        try
        {
            Task<int> pass = dispatcher.ProcessBatchAsync(stop.Token);
            await HeldAsync(hold);
            await stop.CancelAsync();

            await Should.ThrowAsync<OperationCanceledException>(
                pass.WaitAsync(Budget, TestContext.Current.CancellationToken));
        }
        finally
        {
            hold.Release();
        }

        // Still leased, for the lease's end to return, as a stop leaves any row it did not deliver.
        OutboxMessage row = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        row.Attempts.ShouldBe(1);
        row.LastError.ShouldBeNull();
    }
}
