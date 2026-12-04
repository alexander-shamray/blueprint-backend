using System.Net;
using System.Net.Http.Json;
using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Infrastructure.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application;
using Ordering.Application.Orders;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>The host's wiring of ADR-228: a command's commit wakes the dispatcher, with no tick to find the
/// row.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OutboxWakeTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Caller = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    /// <summary>A clock whose timers fire only when the test says, so the dispatcher's tick is the test's.</summary>
    private sealed class HeldClock : TimeProvider
    {
        private readonly List<Action> _timers = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (_timers)
                _timers.Add(() => callback(state));

            return new Held();
        }

        public void Tick()
        {
            Action[] timers;

            lock (_timers)
                timers = [.. _timers];

            foreach (Action timer in timers)
                timer();
        }

        private sealed class Held : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private OutboxSignal Signal => fixture.Factory.Services.GetRequiredService<OutboxSignal>();

    // The host's own container but for the clock, so the signal it waits on is the one the host's context raises;
    // the fixture's dispatcher is never started, so this is the only loop.
    private OutboxDispatcher DispatcherOn(HeldClock clock) =>
        ActivatorUtilities.CreateInstance<OutboxDispatcher>(fixture.Factory.Services, clock);

    private static bool Published(OutboxMessage row) =>
        row.Lane == OutboxLane.Broker && row.MessageType == typeof(OrderPlaced).FullName && row.ProcessedAt is not null;

    private async Task PlaceAnOrderAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid product = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.ProductPrices (ProductId, Currency, Amount, IsAvailable, UpdatedAt)
            VALUES ({0}, 'EUR', 19.99, 1, SYSDATETIMEOFFSET());
            """,
            product);

        using HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Caller.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, OrderingPermissions.Write);

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/v1/orders",
            new PlaceOrderCommand(
                Guid.CreateVersion7(),
                [new PlaceOrderItem(product, 1)],
                new AddressDto("1 Test Street", null, "Almaty", "050000", "KZ"),
                "EUR"),
            ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>Waits for the command's own Broker row; the budget's cancellation is the failure.</summary>
    private async Task PublishedAsync()
    {
        using CancellationTokenSource bound =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        bound.CancelAfter(Budget);

        while (!(await fixture.OutboxAsync()).Any(Published))
            await Task.Delay(TimeSpan.FromMilliseconds(20), bound.Token);
    }

    [Fact]
    public async Task A_commands_row_is_delivered_with_the_timer_never_ticking()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using OutboxDispatcher dispatcher = DispatcherOn(new HeldClock());
        await dispatcher.StartAsync(ct);

        try
        {
            await PlaceAnOrderAsync();
            await PublishedAsync();
        }
        finally
        {
            await dispatcher.StopAsync(ct);
        }
    }

    [Fact]
    public async Task A_commit_after_an_empty_pass_is_delivered_without_a_tick()
    {
        // The idle service: a pass that claims nothing must leave the wake open, or the next commit waits for a
        // tick this clock may never give. The pass here is started by the signal; the ticks only race it.
        CancellationToken ct = TestContext.Current.CancellationToken;
        HeldClock clock = new();
        using OutboxDispatcher dispatcher = DispatcherOn(clock);
        await dispatcher.StartAsync(ct);

        try
        {
            using CancellationTokenSource bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bound.CancelAfter(Budget);

            // The raised signal starts the pass and is its marker: each pass takes it first, so a signal no
            // longer pending says a pass has started, and the outbox read after it gives the empty claim its
            // round trip.
            Signal.Raise();

            while (Signal.Raised.IsCompleted)
            {
                clock.Tick();
                await Task.Delay(TimeSpan.FromMilliseconds(20), bound.Token);
            }

            (await fixture.OutboxAsync()).ShouldBeEmpty();

            await PlaceAnOrderAsync();
            await PublishedAsync();
        }
        finally
        {
            await dispatcher.StopAsync(ct);
        }
    }
}
