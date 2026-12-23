using Common.Contracts;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Shipping.V1;
using Exchange.TestSupport;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using MessagingRegistration = Exchange.Infrastructure.Messaging.DependencyInjection;

namespace Exchange.Api.Tests;

/// <summary>The events §3.2 has Exchange consume, over the real broker Ordering and Shipping publish into.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ExchangeEventEndpointTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    private readonly Guid _order = Guid.CreateVersion7();
    private readonly Guid _customer = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_packed_order_is_kept_whole_but_for_whose_it_is()
    {
        await PublishAsync(Packed());

        string kept = await fixture.ScalarAsync<string>(
            "SELECT Value = Packed FROM exchange.SaleOrders WHERE OrderId = {0} AND AwaitsDocuments = 1",
            _order);
        kept.ShouldContain("\"B-17\"");
        kept.ShouldContain("\"delivery\"");
        kept.ShouldContain("\"standard\"");
        kept.ShouldNotContain(_customer.ToString(), Case.Insensitive);
    }

    [Fact]
    public async Task What_became_of_an_order_is_kept_whichever_event_comes_first()
    {
        await PublishAsync(new ShipmentDelivered
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = _order,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = _order,
            TrackingNumber = "T-1"
        });
        await PublishAsync(Cancelled());
        await PublishAsync(Packed());

        (await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM exchange.SaleOrders
                WHERE OrderId = {0}
                    AND DeliveredAt IS NOT NULL
                    AND CancelledAt IS NOT NULL
                    AND PackedAt IS NOT NULL
                    AND Packed IS NULL
                    AND AwaitsDocuments = 0
                """,
                _order))
            .ShouldBe(1);
    }

    private OrderPacked Packed() =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = _order,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = _order,
            CustomerId = _customer,
            Revision = 0,
            TotalAmount = 17m,
            Currency = "EUR",
            PricesIncludeTax = true,
            Charges = [new PackedCharge("delivery", 5m, 0m, "standard", 0.2m, 0.83m)],
            Lines =
            [
                new PackedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "C62", 1m, 1m, 12m)
                {
                    LocationId = Guid.CreateVersion7(),
                    TaxCategory = "standard",
                    TaxRate = 0.2m,
                    TaxAmount = 2m,
                    Batches = [new PackedBatch("B-17", 1m)]
                }
            ],
            ErasedUnder = []
        };

    private OrderCancelled Cancelled() =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = _order,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = _order,
            CustomerId = _customer,
            Reason = "changed-mind"
        };

    /// <summary>Publishes as the owner would, and waits for the delivery's inbox row.</summary>
    private async Task PublishAsync<T>(T message)
        where T : class, IIntegrationEvent
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IPublishEndpoint publisher = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();

        // Bounded: a broker refusing the exchange's declaration leaves the publish waiting with no answer.
        using CancellationTokenSource budget =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(DeliveryBudget);

        await publisher.Publish(
            message,
            c =>
            {
                c.MessageId = message.MessageId;
                c.CorrelationId = message.CorrelationId;
            },
            budget.Token);

        // The row commits after the consumer returns, so it is a wait for the delivery and not for the publish.
        while (!(await fixture.InboxAsync(message.MessageId)).Any(r => r.Endpoint == MessagingRegistration.EventsQueue))
            await Task.Delay(TimeSpan.FromMilliseconds(100), budget.Token);
    }
}
