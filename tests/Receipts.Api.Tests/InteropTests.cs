using System.Collections.Concurrent;
using System.Diagnostics;
using Common.Application;
using Common.Contracts.Payments.V1;
using Common.Contracts.Receipts.V1;
using Common.Infrastructure.Outbox;
using MassTransit;
using Receipts.TestSupport;
using Shouldly;
using Xunit;
using MessagingRegistration = Receipts.Infrastructure.Messaging.DependencyInjection;

namespace Receipts.Api.Tests;

/// <summary>An exchange with a neighbour on MassTransit, both ways at once over one broker.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class InteropTests(ServiceFixture fixture) : IAsyncLifetime
{
    // Under the account's own prefix, which ADR-036's grant lets it declare.
    private const string ProbeQueue = "receipts-probe";

    private const int Publishers = 16;

    // Longer than any outage here, so a send that never ends fails where it stands.
    private static readonly TimeSpan Stalled = TimeSpan.FromSeconds(75);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData(2000, false)]
    [InlineData(2000, true)]
    public async Task Messages_cross_both_ways_with_none_lost_and_none_handled_twice(int count, bool restart)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        _ = fixture.Factory.Services;
        ConcurrentQueue<Guid> heard = new();
        await using Neighbour neighbour = await Neighbour.StartAsync(
            fixture,
            cfg => cfg.ReceiveEndpoint(
                ProbeQueue,
                e => e.Handler<ReceiptIssued>(context =>
                {
                    heard.Enqueue(context.MessageId!.Value);
                    return Task.CompletedTask;
                })));

        ReceiptIssued[] issued = [.. Enumerable.Range(0, count).Select(_ => Issued())];
        await fixture.StageOutboxAsync(
            [.. issued.Select(e => OutboxMessage.Stage(
                e, OutboxLane.Broker, e.CorrelationId, fixture.MessageTypes, fixture.OutboxJson))]);
        PaymentCaptured[] captured =
            [.. Enumerable.Range(0, count).Select(_ => Samples.Captured(Guid.CreateVersion7()))];

        // One message each way first, so neither figure is a cold start's.
        await neighbour.PublishAsync(captured[0], ct);
        await fixture.ProcessOutboxBatchAsync();
        await Poll.UntilAsync(InboxAsync, 1);
        await Poll.UntilAsync(() => Task.FromResult(heard.Distinct().Count()), Math.Min(count, 100));

        long start = Stopwatch.GetTimestamp();
        Task<TimeSpan> inbound = InboundAsync();
        Task<TimeSpan> outbound = OutboundAsync();
        if (restart)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(700), ct);
            (await InboxAsync()).ShouldBeLessThan(count, "a restart after the last message proves nothing");
            await fixture.RestartBrokerAsync(TimeSpan.FromSeconds(3));
        }

        TimeSpan into = await inbound;
        TimeSpan outOf = await outbound;

        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(DISTINCT OrderId) FROM receipts.OrderCaptures"))
            .ShouldBe(count);
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM receipts.OrderCaptures")).ShouldBe(count);
        heard.Distinct().Order().ShouldBe(issued.Select(e => e.MessageId).Order());
        (await fixture.QueueDepthAsync($"{MessagingRegistration.EventsQueue}_error")).ShouldBe(0);
        (await fixture.QueueDepthAsync($"{MessagingRegistration.EventsQueue}_skipped")).ShouldBe(0);

        await File.AppendAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "interop.log"),
            $"restart={restart} count={count} in={count / into.TotalSeconds:F0}/s " +
            $"out={count / outOf.TotalSeconds:F0}/s copies={heard.Count - count}{Environment.NewLine}",
            ct);

        async Task<TimeSpan> InboundAsync()
        {
            await Parallel.ForEachAsync(
                captured.Skip(1),
                new ParallelOptions { MaxDegreeOfParallelism = Publishers, CancellationToken = ct },
                async (message, token) => await neighbour
                    .PublishAsync(message, token)
                    .WaitAsync(Stalled, token));
            await Poll.UntilAsync(InboxAsync, count);
            return Stopwatch.GetElapsedTime(start);
        }

        async Task<TimeSpan> OutboundAsync()
        {
            // Rows a blocked pass handed back are leased for a while, which the timer's next passes would wait out.
            DateTimeOffset deadline = DateTimeOffset.UtcNow + Poll.Budget;
            while (heard.Distinct().Count() < count && DateTimeOffset.UtcNow < deadline)
            {
                if (await fixture.ProcessOutboxBatchAsync().WaitAsync(Stalled, ct) == 0)
                    await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
            }

            return Stopwatch.GetElapsedTime(start);
        }

        Task<int> InboxAsync() => fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM receipts.InboxMessages");
    }

    private static ReceiptIssued Issued() =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = Guid.CreateVersion7(),
            ReceiptId = Guid.CreateVersion7(),
            Kind = ReceiptKinds.Sale
        };
}
