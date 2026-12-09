using System.Collections.Concurrent;
using Common.Contracts.Ordering.V1;
using Common.Infrastructure.Inbox;
using Common.TestSupport;
using Loyalty.Contracts.V1;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Privacy.TestSupport;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using Shouldly;
using Xunit;
using V2 = Common.Contracts.Ordering.V2;

namespace Privacy.Api.Tests;

/// <summary>A service outside the platform, on the broker account the shipped example declares (ADR-278).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OutsideServiceTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string OwnExchange = "Loyalty.Contracts.V1:PointsEarned";
    private const string PlatformExchange = "Common.Contracts.Ordering.V1:OrderConfirmed";

    private static readonly TimeSpan DeliveryBudget = TimeSpan.FromSeconds(30);

    private readonly string _queue = $"loyalty-events-{Guid.NewGuid():N}";

    private Uri _broker = null!;

    // OutsideResponderTests gives the same account a narrower grant, which the fixture's wait takes for this one.
    public async ValueTask InitializeAsync()
    {
        _broker = await fixture.ImportBrokerAccountAsync("outside-service.json");
        await EventuallyAsync(
            async () => await PublishRefusedAsync(OwnExchange) is null,
            "the account's own grant is applied");
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task It_hears_a_platform_event_and_publishes_one_of_its_own()
    {
        await RunAsync(new Received(), async (_, received) =>
        {
            OrderConfirmed confirmed = Confirmed();
            await PublishAsOrderingAsync(confirmed);

            await EventuallyAsync(() => received.Earned.Contains(confirmed.OrderId), "its own event came back to it");
            received.Confirmed.ShouldContain(confirmed.OrderId);
        });
    }

    [Fact]
    public async Task It_hears_version_2_of_the_event_on_the_same_grant()
    {
        await RunAsync(new Received(), async (_, received) =>
        {
            OrderConfirmed shape = Confirmed();
            await PublishAsOrderingAsync(new V2.OrderConfirmed
            {
                MessageId = shape.MessageId,
                CorrelationId = shape.CorrelationId,
                OccurredAt = shape.OccurredAt,
                OrderId = shape.OrderId,
                CustomerId = shape.CustomerId,
                TotalAmount = shape.TotalAmount,
                Currency = shape.Currency,
                Lines = [],
                ErasedUnder = []
            });

            await EventuallyAsync(
                () => received.Confirmed.Contains(shape.OrderId),
                "the example names both versions, so a copy of it outlives the change of version (ADR-281)");
        });
    }

    [Theory]
    [InlineData(nameof(OrderConfirmed))]
    [InlineData(nameof(PointsEarned))]
    public async Task Its_failure_on_either_event_publishes_a_fault(string failing)
    {
        await RunAsync(new Received { Failing = failing }, async (_, received) =>
        {
            OrderConfirmed confirmed = Confirmed();
            await PublishAsOrderingAsync(confirmed);

            await EventuallyAsync(
                () => received.Faults.Contains((failing, confirmed.OrderId)),
                $"the fault of {failing} reached its exchange");
        });
    }

    [Fact]
    public async Task A_platform_event_through_its_own_exchange_is_refused_by_the_source_check()
    {
        await RunAsync(new Received(), async (bus, received) =>
        {
            OrderConfirmed forged = Confirmed();
            OrderConfirmed genuine = Confirmed();

            ISendEndpoint own = await bus.GetSendEndpoint(new Uri($"exchange:{OwnExchange}"));
            await own.Send(forged, TestContext.Current.CancellationToken);
            await PublishAsOrderingAsync(genuine);

            await EventuallyAsync(
                () => received.Skipped.Contains(forged.OrderId) && received.Confirmed.Contains(genuine.OrderId),
                "the forged event is parked and the genuine one consumed");
            received.Confirmed.ShouldNotContain(forged.OrderId, "the exchange it came through is not the type's");
        });
    }

    [Fact]
    public async Task The_broker_refuses_it_the_platform_events_exchange()
    {
        await PublishRawAsync(OwnExchange);

        ShutdownEventArgs? refusal = await PublishRefusedAsync(PlatformExchange);

        refusal.ShouldNotBeNull("the account's write stops at its own exchanges");
        ((int)refusal.ReplyCode).ShouldBe(Constants.AccessRefused);
        refusal.ReplyText.ShouldContain("write access");
    }

    private static OrderConfirmed Confirmed()
    {
        Guid order = Guid.CreateVersion7();
        return new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = order,
            OccurredAt = DateTimeOffset.UtcNow,
            OrderId = order,
            CustomerId = Guid.CreateVersion7(),
            TotalAmount = 10m,
            Currency = "EUR",
            Lines = []
        };
    }

    private async Task RunAsync(Received received, Func<IBus, Received, Task> body)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(received);
        services.AddMassTransit(x =>
        {
            x.AddConsumer<ConfirmedConsumer>();
            x.AddConsumer<EarnedConsumer>();
            x.AddConsumer<FaultConsumer>();
            x.AddConsumer<SkippedConsumer>();
            x.UsingRabbitMq((context, cfg) =>
            {
                cfg.Host(_broker);
                cfg.ReceiveEndpoint(
                    _queue,
                    e =>
                    {
                        e.UseSourceExchangeCheck(context);
                        e.ConfigureConsumer<ConfirmedConsumer>(context);
                        e.ConfigureConsumer<EarnedConsumer>(context);
                    });
                cfg.ReceiveEndpoint($"{_queue}-faults", e => e.ConfigureConsumer<FaultConsumer>(context));
                cfg.ReceiveEndpoint(
                    $"{_queue}_skipped",
                    e =>
                    {
                        e.ConfigureConsumeTopology = false;
                        e.ConfigureConsumer<SkippedConsumer>(context);
                    });
            });
        });

        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        IBusControl bus = provider.GetRequiredService<IBusControl>();
        await BoundedBus.StartAsync(bus);
        try
        {
            await body(bus, received);
        }
        finally
        {
            await BoundedBus.StopAsync(bus);
        }
    }

    private async Task PublishAsOrderingAsync<T>(T confirmed)
        where T : class
    {
        const string owner = "ordering";
        UriBuilder broker = new(_broker) { UserName = $"{owner}-svc", Password = $"local-dev-{owner}" };
        IBusControl ordering = Bus.Factory.CreateUsingRabbitMq(cfg => cfg.Host(broker.Uri));
        await BoundedBus.StartAsync(ordering);
        try
        {
            await ordering.Publish(confirmed, TestContext.Current.CancellationToken);
        }
        finally
        {
            await BoundedBus.StopAsync(ordering);
        }
    }

    /// <summary>Publishes as the account with no MassTransit between, which would retry a refusal for ever.</summary>
    private async Task PublishRawAsync(string exchange)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ConnectionFactory factory = new() { Uri = _broker };
        await using IConnection connection = await factory.CreateConnectionAsync(ct);
        await using IChannel channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true),
            ct);

        await channel.ExchangeDeclareAsync(exchange, ExchangeType.Fanout, durable: true, cancellationToken: ct);
        await channel.BasicPublishAsync(exchange, string.Empty, ReadOnlyMemory<byte>.Empty, ct);
    }

    private async Task<ShutdownEventArgs?> PublishRefusedAsync(string exchange)
    {
        try
        {
            await PublishRawAsync(exchange);
            return null;
        }
        catch (OperationInterruptedException refused)
        {
            return refused.ShutdownReason;
        }
    }

    private static Task EventuallyAsync(Func<bool> holds, string because) =>
        EventuallyAsync(() => Task.FromResult(holds()), because);

    private static async Task EventuallyAsync(Func<Task<bool>> holds, string because)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + DeliveryBudget;
        while (!await holds())
        {
            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException($"Not within {DeliveryBudget}: {because}.");

            await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
        }
    }

    public sealed class Received
    {
        public string? Failing { get; init; }

        public ConcurrentBag<Guid> Confirmed { get; } = [];

        public ConcurrentBag<Guid> Earned { get; } = [];

        public ConcurrentBag<Guid> Skipped { get; } = [];

        public ConcurrentBag<(string Event, Guid Order)> Faults { get; } = [];

        public void Fail(string consumed)
        {
            if (Failing == consumed)
                throw new InvalidOperationException($"The outside service could not handle {consumed}.");
        }
    }

    public sealed class ConfirmedConsumer(Received received)
        : IConsumer<OrderConfirmed>, IConsumer<V2.OrderConfirmed>
    {
        public Task Consume(ConsumeContext<V2.OrderConfirmed> context)
        {
            received.Confirmed.Add(context.Message.OrderId);
            return Task.CompletedTask;
        }

        public async Task Consume(ConsumeContext<OrderConfirmed> context)
        {
            received.Fail(nameof(OrderConfirmed));
            received.Confirmed.Add(context.Message.OrderId);
            await context.Publish(new PointsEarned
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = context.Message.CorrelationId,
                OccurredAt = DateTimeOffset.UtcNow,
                OrderId = context.Message.OrderId
            });
        }
    }

    public sealed class EarnedConsumer(Received received) : IConsumer<PointsEarned>
    {
        public Task Consume(ConsumeContext<PointsEarned> context)
        {
            received.Fail(nameof(PointsEarned));
            received.Earned.Add(context.Message.OrderId);
            return Task.CompletedTask;
        }
    }

    public sealed class FaultConsumer(Received received)
        : IConsumer<Fault<OrderConfirmed>>, IConsumer<Fault<PointsEarned>>
    {
        public Task Consume(ConsumeContext<Fault<OrderConfirmed>> context)
        {
            received.Faults.Add((nameof(OrderConfirmed), context.Message.Message.OrderId));
            return Task.CompletedTask;
        }

        public Task Consume(ConsumeContext<Fault<PointsEarned>> context)
        {
            received.Faults.Add((nameof(PointsEarned), context.Message.Message.OrderId));
            return Task.CompletedTask;
        }
    }

    public sealed class SkippedConsumer(Received received) : IConsumer<OrderConfirmed>
    {
        public Task Consume(ConsumeContext<OrderConfirmed> context)
        {
            received.Skipped.Add(context.Message.OrderId);
            return Task.CompletedTask;
        }
    }
}
