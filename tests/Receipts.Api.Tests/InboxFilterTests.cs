using System.Diagnostics.Metrics;
using Common.Application;
using Common.Contracts.Payments.V1;
using Common.Infrastructure.Inbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Receipts.Infrastructure.Messaging;
using Receipts.Infrastructure.Persistence;
using Receipts.TestSupport;
using Shouldly;
using Xunit;
using MessagingRegistration = Receipts.Infrastructure.Messaging.DependencyInjection;

namespace Receipts.Api.Tests;

/// <summary>§9.5's inbox over this service's table: the shared suite's facts, on the real broker.</summary>
/// <remarks>The shared suite drives MassTransit's filter in memory, which this service no longer runs (§9.5).</remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class InboxFilterTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string Queue = MessagingRegistration.EventsQueue;

    private Neighbour _neighbour = null!;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        _neighbour = await Neighbour.StartAsync(fixture);
    }

    public ValueTask DisposeAsync() => _neighbour.DisposeAsync();

    [Fact]
    public async Task A_redelivered_message_is_dropped_counted_and_parked_nowhere()
    {
        int skipped = await fixture.QueueDepthAsync($"{Queue}_skipped");
        using SemaphoreSlim suppressed = new(0);
        using MeterListener listener = Suppressions(nameof(PaymentCaptured), suppressed);

        PaymentCaptured message = Samples.Captured(Guid.CreateVersion7());
        await _neighbour.PublishAsync(message, TestContext.Current.CancellationToken);
        await Poll.UntilAsync(() => RowsAsync(message.MessageId), 1);

        await _neighbour.PublishAsync(message, TestContext.Current.CancellationToken);

        (await suppressed.WaitAsync(Poll.Budget, TestContext.Current.CancellationToken)).ShouldBeTrue();
        (await fixture.InboxAsync(message.MessageId)).ShouldHaveSingleItem().Endpoint.ShouldBe(Queue);
        (await CapturesAsync(message.OrderId)).ShouldBe(1);
        (await fixture.QueueDepthAsync($"{Queue}_skipped")).ShouldBe(skipped);
    }

    [Fact]
    public async Task A_row_another_endpoint_wrote_does_not_drop_the_message_here()
    {
        PaymentCaptured message = Samples.Captured(Guid.CreateVersion7());
        await fixture.StageInboxAsync(new InboxMessage(message.MessageId, "another", DateTimeOffset.UtcNow));

        await _neighbour.PublishAsync(message, TestContext.Current.CancellationToken);

        await Poll.UntilAsync(() => RowsAsync(message.MessageId), 2);
        (await CapturesAsync(message.OrderId)).ShouldBe(1);
    }

    [Fact]
    public async Task The_consumers_context_is_the_services_own_instance()
    {
        // A second context in the scope would commit the inbox row in its own transaction (§9.5).
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        scope.ServiceProvider
            .GetRequiredService<DbContext>()
            .ShouldBeSameAs(scope.ServiceProvider.GetRequiredService<ReceiptsDbContext>());
    }

    [Fact]
    public async Task A_handler_that_clears_the_change_tracker_still_leaves_the_inbox_row()
    {
        // §6.3 opens each attempt with ChangeTracker.Clear(), which would take a row staged before the handlers.
        PaymentCaptured message = Samples.Captured(Guid.CreateVersion7());
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        ReceiptsDbContext db = scope.ServiceProvider.GetRequiredService<ReceiptsDbContext>();
        EventConsumer<PaymentCaptured> consumer = ActivatorUtilities.CreateInstance<EventConsumer<PaymentCaptured>>(
            scope.ServiceProvider,
            (IEnumerable<IIntegrationEventHandler<PaymentCaptured>>)[new Clears(db)]);

        await consumer.ConsumeAsync(message, message.MessageId, Queue, TestContext.Current.CancellationToken);

        (await fixture.InboxAsync(message.MessageId)).ShouldHaveSingleItem().Endpoint.ShouldBe(Queue);
    }

    private sealed class Clears(DbContext db) : IIntegrationEventHandler<PaymentCaptured>
    {
        public Task HandleAsync(PaymentCaptured integrationEvent, CancellationToken ct)
        {
            db.ChangeTracker.Clear();
            return Task.CompletedTask;
        }
    }

    private async Task<int> RowsAsync(Guid messageId) => (await fixture.InboxAsync(messageId)).Count;

    private Task<int> CapturesAsync(Guid order) =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM receipts.OrderCaptures WHERE OrderId = {0}", order);

    private static MeterListener Suppressions(string message, SemaphoreSlim seen)
    {
        MeterListener listener = new()
        {
            InstrumentPublished = (instrument, active) =>
            {
                if (instrument.Meter.Name == "Commerce.Messaging" && instrument.Name == "messaging.inbox.suppressed")
                    active.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (tag.Key == "message" && (string?)tag.Value == message)
                    seen.Release();
            }
        });
        listener.Start();
        return listener;
    }
}
