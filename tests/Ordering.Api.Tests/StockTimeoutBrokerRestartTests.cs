using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Infrastructure.Messaging;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>An Ordering host whose stock timeout outlasts stopping the host and the broker (§9.6).</summary>
/// <remarks>Its own containers (§12.4), because the test restarts the broker under them.</remarks>
public sealed class BrokerRestartFixture : ServiceFixture
{
    /// <summary>Long enough to be still pending when the broker goes down on a loaded runner.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(30);

    protected override OrderingApiFactory CreateFactory() =>
        new RestartFactory(
            ConnectionString,
            BrokerConnectionString,
            RedisCacheConnectionString,
            RedisCoordinationConnectionString);

    private sealed class RestartFactory(string sql, string broker, string? cache, string? coordination)
        : OrderingApiFactory(sql, broker, cache, coordination)
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting(
                $"{OrderFulfilmentTimeouts.SectionName}:{nameof(OrderFulfilmentTimeouts.StockTimeoutDelay)}",
                Delay.ToString("c"));
        }
    }
}

[CollectionDefinition(nameof(BrokerRestartCollection))]
[Trait("Category", "Integration")]
public sealed class BrokerRestartCollection : ICollectionFixture<BrokerRestartFixture>;

/// <summary>A pending saga timeout is kept by the broker over its own restart (ADR-438).</summary>
[Collection(nameof(BrokerRestartCollection))]
public sealed class StockTimeoutBrokerRestartTests(BrokerRestartFixture fixture)
{
    private static readonly TimeSpan Budget = BrokerRestartFixture.Delay + TimeSpan.FromSeconds(60);

    [Fact]
    public async Task A_pending_stock_timeout_arrives_after_the_broker_restarts()
    {
        await fixture.WaitForEndpointsAsync();
        Guid orderId = Guid.CreateVersion7();
        DateTimeOffset published = DateTimeOffset.UtcNow;

        await PublishPlacedAsync(orderId);
        await Eventually(() => SagaRowsAsync(orderId), 1, "the saga handled OrderPlaced, which arms the timeout");
        await Eventually(
            () => fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.OutboxMessage"),
            0,
            "the saga's outbox has handed the scheduled message to the broker");

        DateTimeOffset down = await fixture.RestartBrokerAsync();

        // Otherwise the queue kept the expiry and not the delayed exchange, and the test shows nothing.
        down.ShouldBeLessThan(published + BrokerRestartFixture.Delay, "the timeout was pending at the restart");

        await Eventually(
            () => SagaRowsAsync(orderId),
            0,
            "the timeout armed before the restart cancels the order and finalises the instance");
    }

    private Task<int> SagaRowsAsync(Guid orderId) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.OrderFulfilmentStates WHERE CorrelationId = {0}",
            orderId);

    private async Task PublishPlacedAsync(Guid orderId)
    {
        OrderPlaced placed = new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = orderId,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = orderId,
            CustomerId = Guid.CreateVersion7(),
            TotalAmount = 19.99m,
            AuthorisationAmount = 19.99m,
            Currency = "EUR",
            Lines = [new PlacedLine(Guid.CreateVersion7(), Guid.CreateVersion7(), "C62", 1, 19.99m)],
            ErasedUnder = []
        };

        await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(
                placed,
                c =>
                {
                    c.MessageId = placed.MessageId;
                    c.CorrelationId = placed.CorrelationId;
                },
                TestContext.Current.CancellationToken);
    }

    private static async Task Eventually(Func<Task<int>> read, int expected, string because)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + Budget;
        int actual = await read();

        while (actual != expected && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
            actual = await read();
        }

        actual.ShouldBe(expected, because);
    }
}
