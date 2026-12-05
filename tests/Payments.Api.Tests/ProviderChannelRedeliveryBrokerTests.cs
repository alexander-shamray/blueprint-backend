using MassTransit;
using Payments.Application.Provider;
using Payments.Infrastructure.Messaging;
using Payments.TestSupport;
using Polly.CircuitBreaker;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary><see cref="ProviderChannelRedelivery"/> over a real broker: a held message comes back through its delayed
/// exchange, and the endpoint never stops.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ProviderChannelRedeliveryBrokerTests(ServiceFixture fixture)
{
    /// <summary>Under the <c>payments-</c> prefix ADR-036 grants <c>payments-svc</c> for its own queues.</summary>
    private const string Queue = "payments-kill-switch-probe";

    /// <summary>Short, so the redelivery lands inside the test rather than after a break.</summary>
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(1);

    /// <summary>How long a step is given past its own delay, generous for a loaded runner.</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    public sealed record Probe(Guid Id);

    /// <summary>Held on its first delivery, as by an open circuit, and answered on the next.</summary>
    private sealed class OnceHeldConsumer : IConsumer<Probe>
    {
        private int _deliveries;

        public TaskCompletionSource Answered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Deliveries => Volatile.Read(ref _deliveries);

        public Task Consume(ConsumeContext<Probe> context)
        {
            if (Interlocked.Increment(ref _deliveries) == 1)
                throw new PaymentChannelCircuitOpenException("default", new BrokenCircuitException());

            Answered.TrySetResult();
            return Task.CompletedTask;
        }
    }

    private sealed class Stops : IReceiveEndpointObserver
    {
        public bool Stopped { get; private set; }

        public Task Ready(ReceiveEndpointReady ready) => Task.CompletedTask;

        public Task Stopping(ReceiveEndpointStopping stopping) => Task.CompletedTask;

        public Task Completed(ReceiveEndpointCompleted completed)
        {
            Stopped = true;
            return Task.CompletedTask;
        }

        public Task Faulted(ReceiveEndpointFaulted faulted) => Task.CompletedTask;
    }

    [Fact]
    public async Task A_held_message_is_redelivered_after_the_delay_and_the_endpoint_stays_up()
    {
        OnceHeldConsumer consumer = new();
        Stops stops = new();
        IBusControl bus = Bus.Factory.CreateUsingRabbitMq(cfg =>
        {
            cfg.Host(new Uri(fixture.BrokerAddress));
            cfg.UseDelayedMessageScheduler();
            cfg.ReceiveEndpoint(
                Queue,
                e =>
                {
                    // Binding this test's message-type exchange is outside payments-svc's grant (ADR-036).
                    e.ConfigureConsumeTopology = false;
                    // payments-svc reads no fault exchange outside its consumed namespaces, Probe's included (ADR-190).
                    e.PublishFaults = false;
                    e.UseDelayedRedelivery(r => ProviderChannelRedelivery.Configure(r, Delay));
                    e.UseMessageRetry(r =>
                    {
                        r.Ignore<PaymentChannelCircuitOpenException>();
                        r.Immediate(1);
                    });
                    e.Consumer(() => consumer);
                    e.ConnectReceiveEndpointObserver(stops);
                });
        });

        await bus.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            ISendEndpoint endpoint = await bus.GetSendEndpoint(new Uri($"queue:{Queue}"));
            await endpoint.Send(new Probe(Guid.CreateVersion7()), TestContext.Current.CancellationToken);

            await consumer.Answered.Task.WaitAsync(Delay + Budget, TestContext.Current.CancellationToken);

            consumer.Deliveries.ShouldBe(2, "held once, not retried in memory, then delivered again");
            stops.Stopped.ShouldBeFalse("a held message leaves the endpoint serving every other channel");
            bus.CheckHealth().Status.ShouldBe(BusHealthStatus.Healthy);
        }
        finally
        {
            await bus.StopAsync(CancellationToken.None);
        }
    }
}
