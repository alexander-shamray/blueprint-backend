using System.Net;
using Common.Application;
using Common.Domain;
using Common.Infrastructure.Outbox;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application.Orders;
using Ordering.Application.Orders.AmendOrder;
using Ordering.Application.Orders.CancelOrder;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Shouldly;
using Xunit;
// Aliased because Common.Application has a DependencyInjection too.
using MessagingRegistration = Ordering.Infrastructure.Messaging.DependencyInjection;

namespace Ordering.Api.Tests;

/// <summary>An Ordering host whose customers have two seconds to answer, short enough to watch run out.</summary>
/// <remarks>Its own containers, for <see cref="ShortStockTimeoutFixture"/>'s reason.</remarks>
public sealed class ShortConsentTimeoutFixture : ServiceFixture
{
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(2);

    protected override OrderingApiFactory CreateFactory() =>
        new ShortConsentTimeoutFactory(
            ConnectionString,
            BrokerConnectionString,
            RedisCacheConnectionString,
            RedisCoordinationConnectionString);

    private sealed class ShortConsentTimeoutFactory(string sql, string broker, string? cache, string? coordination)
        : OrderingApiFactory(sql, broker, cache, coordination)
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting(
                $"{OrderAmendmentOptions.SectionName}:{nameof(OrderAmendmentOptions.ConsentTimeout)}",
                Delay.ToString("c"));
        }
    }
}

[CollectionDefinition(nameof(ShortConsentTimeoutCollection))]
[Trait("Category", "Integration")]
public sealed class ShortConsentTimeoutCollection : ICollectionFixture<ShortConsentTimeoutFixture>;

/// <summary>A proposal's expiry as production delivers it: nothing in the test sends the timer (ADR-335).</summary>
[Collection(nameof(ShortConsentTimeoutCollection))]
public sealed class ProposalTimerTests(ShortConsentTimeoutFixture fixture) : IAsyncLifetime
{
    /// <summary>The delay, then the outbox's and the delayed exchange's own latency on a loaded runner.</summary>
    private static readonly TimeSpan Budget = ShortConsentTimeoutFixture.Delay + TimeSpan.FromSeconds(60);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData(false, ProposalState.Expired)]
    [InlineData(true, ProposalState.Declined)]
    public async Task The_timer_closes_a_proposal_nobody_answered_and_leaves_one_somebody_did(
        bool answered,
        ProposalState state)
    {
        Order order = await SeedAsync();
        Guid proposal = Guid.CreateVersion7();

        await AmendAsync(order, proposal);
        if (answered)
            (await DeclineAsync(order, proposal)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // The fixture's host runs no dispatcher, whose pass over the Local lane arms the timer.
        await fixture.ProcessOutboxBatchAsync();

        // Waited for, since the filter writes its row after the consumer returns (§9.5).
        await TimerHandledAsync();

        AmendmentProposal held = (await ReadAsync(order)).Proposals.ShouldHaveSingleItem();
        held.State.ShouldBe(state);
        (await fixture.OutboxAsync())
            .Count(r => r.Lane == OutboxLane.Broker &&
                r.MessageType.Contains("OrderAmendmentClosed", StringComparison.Ordinal))
            .ShouldBe(1, "a proposal ends once, and one event says so");
    }

    private async Task<Order> SeedAsync()
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        Order order = Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [
                new(ProductId.New(), "KGM", 2m, Money.Of(4m, "EUR"), 0m),
                new(ProductId.New(), UnitsOfMeasure.Piece, 3m, Money.Of(2.50m, "EUR"), 0m)
            ],
            "EUR",
            [],
            now,
            SubstitutionPolicy.Ask);
        order.ConfirmStock(now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), now);
        order.ClearDomainEvents();
        db.Orders.Add(order);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        return order;
    }

    // As the picking service's command is dispatched: more apples than the order's bound, and no bread.
    private async Task AmendAsync(Order order, Guid amendment)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        Result result = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(
            new AmendOrderCommand(
                order.Id.Value,
                amendment,
                [new AmendedQuantity(order.Lines[0].Id.Value, 3m), new AmendedQuantity(order.Lines[1].Id.Value, 0m)],
                CommandOrigin.System),
            TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
    }

    private async Task<HttpResponseMessage> DeclineAsync(Order order, Guid proposal)
    {
        using HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, order.CustomerId.Value.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, OrderingPermissions.Write);

        return await client.PostAsync(
            $"/v1/orders/{order.Id.Value}/proposals/{proposal}/decline",
            content: null,
            TestContext.Current.CancellationToken);
    }

    private async Task<Order> ReadAsync(Order order)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return (await scope.ServiceProvider
            .GetRequiredService<IOrderRepository>()
            .GetAsync(order.Id, TestContext.Current.CancellationToken))!;
    }

    private async Task TimerHandledAsync()
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + Budget;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if ((await fixture.InboxAsync()).Any(r => r.Endpoint == MessagingRegistration.ProposalTimersQueue))
                return;

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        throw new TimeoutException($"No timer was handled on {MessagingRegistration.ProposalTimersQueue}.");
    }
}
