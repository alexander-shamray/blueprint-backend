using Common.Infrastructure.Processes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application.Orders.GetSagaState;
using Ordering.Infrastructure;
using Ordering.Infrastructure.Messaging;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>What §13.6's stuck-process gauge reads of the saga, against the real table (ADR-277).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class FulfilmentProcessStatsTests(ServiceFixture fixture) : IAsyncLifetime
{
    private readonly List<ServiceProvider> _providers = [];

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public async ValueTask DisposeAsync()
    {
        foreach (ServiceProvider provider in _providers)
            await provider.DisposeAsync();
    }

    [Fact]
    public void Every_state_the_machine_rests_in_has_a_limit_an_hour_past_its_last_timer()
    {
        IProcessStats stats = NewStats();

        // Written out, so a delay that moves is read here as the limit that moves with it.
        stats.Limits.ShouldBe(
            new Dictionary<string, TimeSpan>
            {
                ["AwaitingStock"] = TimeSpan.FromMinutes(65),
                ["AwaitingPayment"] = TimeSpan.FromHours(2),
                ["EndingPayment"] = TimeSpan.FromMinutes(75),
                ["AwaitingPrice"] = TimeSpan.FromMinutes(135),
                ["AwaitingConfirmation"] = TimeSpan.FromMinutes(70),
                ["Confirmed"] = TimeSpan.FromHours(73),
                ["Compensating"] = TimeSpan.FromMinutes(75)
            },
            ignoreOrder: true);

        // The machine's own list, since a state with no limit is a state nothing alerts on.
        stats.Limits.Keys.ShouldBe(
            new OrderFulfilmentSaga().States.Select(s => s.Name).Where(n => n is not ("Initial" or "Final")),
            ignoreOrder: true);
    }

    [Fact]
    public void A_configured_delay_moves_the_limit_of_every_state_it_is_armed_in()
    {
        IProcessStats stats = NewStats(("Saga:ReleaseTimeoutDelay", "02:00:00"));

        stats.Limits["Compensating"].ShouldBe(TimeSpan.FromHours(3));
        stats.Limits["AwaitingPayment"].ShouldBe(TimeSpan.FromHours(2));
    }

    [Theory]
    [InlineData("Ordering:PriceHold:OverallLimit", "01:30:00")]
    [InlineData("Saga:PaymentTimeoutDelay", "01:30:00")]
    public void A_payment_is_waited_for_as_long_as_the_longer_of_a_held_price_s_limit_and_the_usual_wait(
        string key,
        string value) =>
        NewStats((key, value)).Limits["AwaitingPayment"].ShouldBe(TimeSpan.FromMinutes(150));

    [Fact]
    public void The_gauge_and_the_read_name_the_process_alike() =>
        NewStats().Process.ShouldBe(OrderFulfilmentProcess.Name);

    [Fact]
    public async Task The_age_is_the_state_s_and_not_the_instance_s()
    {
        // Confirmed for two hours on an order placed three days ago, the ordinary shape of a despatch wait.
        await SeedAsync("Confirmed", startedHoursAgo: 72, enteredHoursAgo: 2);
        await SeedAsync("Confirmed", startedHoursAgo: 5, enteredHoursAgo: 1);

        NewStats().OldestAgeSeconds("Confirmed").ShouldBeInRange(7_100, 7_400);
    }

    [Fact]
    public async Task Only_the_state_asked_for_is_read()
    {
        await SeedAsync("Confirmed", startedHoursAgo: 72, enteredHoursAgo: 71);

        NewStats().OldestAgeSeconds("AwaitingStock").ShouldBe(0);
    }

    [Fact]
    public async Task An_instance_with_no_entry_time_counts_from_its_start()
    {
        // Skipped, it would be a lost timer nothing sees; a stamped neighbour must not hide it either.
        await SeedAsync("AwaitingPayment", startedHoursAgo: 4, enteredHoursAgo: null);
        await SeedAsync("AwaitingPayment", startedHoursAgo: 9, enteredHoursAgo: 1);

        NewStats().OldestAgeSeconds("AwaitingPayment").ShouldBeInRange(14_300, 14_600);
    }

    [Fact]
    public async Task The_read_takes_the_state_s_index_alone_on_a_plan_compiled_against_an_empty_table()
    {
        // The case ADR-195 measured on the outbox: a plan compiled on an empty table stays while the rows pile up.
        await fixture.ClearPlanCacheAsync();

        NewStats().OldestAgeSeconds("AwaitingStock").ShouldBe(0);

        (await fixture.CachedPlanIndexesAsync("%MIN(StateEnteredAt)%OrderFulfilmentStates%"))
            .ShouldBe("[IX_OrderFulfilmentStates_CurrentState_StateEnteredAt]");
    }

    private Task SeedAsync(string state, int startedHoursAgo, int? enteredHoursAgo)
    {
        // On the clock the query measures against, so a skew between this host and the container moves nothing.
        string entered = enteredHoursAgo is { } hours ? $"DATEADD(hour, -{hours}, SYSDATETIMEOFFSET())" : "NULL";

        return fixture.ExecuteAsync(
            $$"""
            INSERT INTO ordering.OrderFulfilmentStates
                (CorrelationId, CurrentState, OrderId, Total, Currency, StartedAt, StateEnteredAt)
            VALUES
                ({0}, {1}, {0}, 10.0000, 'EUR', DATEADD(hour, -{{startedHoursAgo}}, SYSDATETIMEOFFSET()), {{entered}})
            """,
            Guid.CreateVersion7(),
            state);
    }

    /// <summary>Resolved through the real registration, which is where the bounded connection is chosen.</summary>
    private IProcessStats NewStats(params (string Key, string Value)[] settings)
    {
        Dictionary<string, string?> configuration = new()
        {
            ["ConnectionStrings:Ordering"] = fixture.ConnectionString,
            // Read eagerly and unreachable (§12.4), since no bus and no Redis client starts here.
            ["ConnectionStrings:RabbitMq"] = "amqp://guest:guest@ordering-rabbit.invalid:5672",
            ["ConnectionStrings:RedisCache"] = "ordering-redis.invalid:6379",
            ["ConnectionStrings:RedisCoordination"] = "ordering-redis.invalid:6380"
        };

        foreach ((string key, string value) in settings)
            configuration[key] = value;

        ServiceProvider provider = new ServiceCollection()
            .AddLogging()
            .AddOrderingInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(configuration).Build())
            .BuildServiceProvider();

        _providers.Add(provider);

        return provider.GetServices<IProcessStats>().ShouldHaveSingleItem();
    }
}
