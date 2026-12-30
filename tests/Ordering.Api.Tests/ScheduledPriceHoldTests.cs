using Common.Contracts;
using Common.Contracts.Inventory.V1;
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

/// <summary>An Ordering host whose usual payment wait is short enough to watch fire (§9.6, §14.1's lever).</summary>
/// <remarks>Its own containers, for <see cref="ShortStockTimeoutFixture"/>'s reason.</remarks>
public sealed class ShortPaymentWaitFixture : ServiceFixture
{
    /// <summary>Far enough past every deadline below that a slow runner still reads the saga between the two.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(12);

    protected override OrderingApiFactory CreateFactory() =>
        new ShortPaymentWaitFactory(
            ConnectionString,
            BrokerConnectionString,
            RedisCacheConnectionString,
            RedisCoordinationConnectionString);

    private sealed class ShortPaymentWaitFactory(string sql, string broker, string? cache, string? coordination)
        : OrderingApiFactory(sql, broker, cache, coordination)
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting(
                $"{OrderFulfilmentTimeouts.SectionName}:{nameof(OrderFulfilmentTimeouts.PaymentTimeoutDelay)}",
                Delay.ToString("c"));
        }
    }
}

[CollectionDefinition(nameof(ShortPaymentWaitCollection))]
[Trait("Category", "Integration")]
public sealed class ShortPaymentWaitCollection : ICollectionFixture<ShortPaymentWaitFixture>;

/// <summary>§9.6's payment timer over the real delayed exchange, which recalls nothing it is given (ADR-021).</summary>
/// <remarks>No test publishes an expiry: each is counted by the row its arrival leaves in the inbox (§9.5).</remarks>
[Collection(nameof(ShortPaymentWaitCollection))]
public sealed class ScheduledPriceHoldTests(ShortPaymentWaitFixture fixture) : IAsyncLifetime
{
    private static readonly TimeSpan Hold = TimeSpan.FromSeconds(8);

    /// <summary>The longest wait, then the outbox's and the exchange's own latency on a loaded runner.</summary>
    private static readonly TimeSpan Budget = ShortPaymentWaitFixture.Delay + TimeSpan.FromSeconds(60);

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await fixture.WaitForEndpointsAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_hold_cancelled_before_its_deadline_waits_for_the_timer_of_compensation_and_not_for_its_own()
    {
        Guid orderId = await AwaitPaymentAsync(DateTimeOffset.UtcNow + Hold);
        Guid? first = await TokenAsync(orderId);

        await PublishAsync(Cancelled(orderId));
        await Eventually(() => InStateAsync(orderId, "Compensating"), 1, "the cancellation is compensated");
        (await TokenAsync(orderId)).ShouldNotBe(first, "each arming mints a token, which tells the two apart too");

        await PublishAsync(Released(orderId));
        await Eventually(() => SettledAsync(orderId), 1, "the stock half has come to rest");

        // Four events were published, so the fifth row is the hold's own timer.
        await Eventually(ArrivalsAsync, 5, "the first timer still arrives, since the scheduler recalls nothing");
        (await InStateAsync(orderId, "Compensating")).ShouldBe(1, "and it ends nothing");

        await Eventually(() => SagaRowsAsync(orderId), 0, "the timer armed on the way in ends the wait");
        await Eventually(ArrivalsAsync, 6, "and it is the second to arrive");
    }

    [Fact]
    public async Task A_hold_extended_before_its_deadline_is_checked_at_the_later_one_and_ends_where_no_answer_comes()
    {
        DateTimeOffset heldUntil = DateTimeOffset.UtcNow + Hold;
        Guid orderId = await AwaitPaymentAsync(heldUntil);

        // Late enough that the first timer is read as arrived before the second is due.
        await PublishAsync(Extended(orderId, heldUntil + ShortPaymentWaitFixture.Delay));

        // Three events were published, so the fourth row is the first timer.
        await Eventually(ArrivalsAsync, 4, "the first timer still arrives");
        (await CheckingAsync(orderId)).ShouldBe(0, "and asks nothing, its deadline having moved");

        await Eventually(() => CheckingAsync(orderId), 1, "the timer of the later deadline asks about the price");
        (await InStateAsync(orderId, "AwaitingPayment")).ShouldBe(1, "and the payment is still waited for");

        // To its end, so that no timer of this saga arrives in the other case's count.
        await Eventually(() => InStateAsync(orderId, "Compensating"), 1, "no order answers, so the wait ends");
        await PublishAsync(Released(orderId));
        await Eventually(() => SagaRowsAsync(orderId), 0, "and the compensation's timer ends the saga");
        // Four events and four timers. The last row follows its consumer (§9.5), and would outlive the next reset.
        await Eventually(ArrivalsAsync, 8, "and the last timer's row is written");
    }

    private async Task<Guid> AwaitPaymentAsync(DateTimeOffset heldUntil)
    {
        Guid orderId = Guid.CreateVersion7();

        await PublishAsync(Placed(orderId, heldUntil));
        await Eventually(() => InStateAsync(orderId, "AwaitingStock"), 1, "the order starts a saga");
        await PublishAsync(Reserved(orderId));
        await Eventually(() => InStateAsync(orderId, "AwaitingPayment"), 1, "the stock is reserved");

        return orderId;
    }

    /// <summary>What the saga's endpoint has handled, a discarded timer included (§9.5).</summary>
    private async Task<int> ArrivalsAsync() =>
        (await fixture.InboxAsync()).Count(r => r.Endpoint == DependencyInjection.FulfilmentSagaQueue);

    private Task<int> SagaRowsAsync(Guid orderId) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.OrderFulfilmentStates WHERE CorrelationId = {0}",
            orderId);

    private Task<int> InStateAsync(Guid orderId, string state) =>
        fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM ordering.OrderFulfilmentStates
            WHERE CorrelationId = {0}
                AND CurrentState = {1}
            """,
            orderId,
            state);

    private Task<int> SettledAsync(Guid orderId) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.OrderFulfilmentStates " +
            "WHERE CorrelationId = {0} AND StockReleaseSettled = 1",
            orderId);

    private Task<int> CheckingAsync(Guid orderId) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.OrderFulfilmentStates " +
            "WHERE CorrelationId = {0} AND PriceCheckPending = 1",
            orderId);

    private Task<Guid?> TokenAsync(Guid orderId) =>
        fixture.ScalarAsync<Guid?>(
            "SELECT Value = PaymentTimeoutTokenId FROM ordering.OrderFulfilmentStates WHERE CorrelationId = {0}",
            orderId);

    private static OrderPlaced Placed(Guid orderId, DateTimeOffset heldUntil) => new()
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
        ErasedUnder = [],
        PriceHeldUntil = heldUntil,
        PriceLimit = heldUntil + TimeSpan.FromHours(1)
    };

    private static StockReserved Reserved(Guid orderId) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = orderId
    };

    private static StockReleased Released(Guid orderId) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = orderId
    };

    private static OrderPriceHoldExtended Extended(Guid orderId, DateTimeOffset heldUntil) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = orderId,
        Attempt = 1,
        PriceHeldUntil = heldUntil
    };

    private static OrderCancelled Cancelled(Guid orderId) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = orderId,
        OccurredAt = DateTimeOffset.UtcNow,
        OrderId = orderId,
        CustomerId = Guid.CreateVersion7(),
        Reason = CancelReasons.CustomerRequest,
        Origin = CancelOrigins.User
    };

    private async Task PublishAsync<T>(T message)
        where T : class, IIntegrationEvent =>
        await fixture.Factory.Services
            .GetRequiredService<IBus>()
            .Publish(
                message,
                c =>
                {
                    c.MessageId = message.MessageId;
                    c.CorrelationId = message.CorrelationId;
                },
                TestContext.Current.CancellationToken);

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
