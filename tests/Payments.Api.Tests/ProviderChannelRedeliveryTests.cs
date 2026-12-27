using Common.TestSupport;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Infrastructure.Messaging;
using Shouldly;
using WireMock.RequestBuilders;
using WireMock.Server;
using Xunit;
using Response = WireMock.ResponseBuilders.Response;

namespace Payments.Api.Tests;

/// <summary><see cref="ProviderChannelRedelivery"/> at the pinned MassTransit, on Payments' endpoint shape.</summary>
public sealed class ProviderChannelRedeliveryTests : IDisposable
{
    private const string Queue = "kill-switch-probe";

    /// <summary>Immediate, so a message's ladder is milliseconds; the retries still precede its fault.</summary>
    private const int Retries = 5;

    /// <summary>Short, so a held message comes back inside the test rather than after a break.</summary>
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    private readonly WireMockServer _down = PaymentChannelsTests.Loopback();
    private readonly WireMockServer _up = PaymentChannelsTests.Loopback();

    public void Dispose()
    {
        _down.Dispose();
        _up.Dispose();
    }

    public sealed record VoidProbe(string Channel);

    /// <summary>Every call into the consumer per channel, a redelivery's and a retry's as much as the first.</summary>
    private sealed class Attempts
    {
        private int _down;
        private int _up;
        private int _downRetried;
        private int _downRedelivered;

        public int Down => Volatile.Read(ref _down);

        public int Up => Volatile.Read(ref _up);

        /// <summary>Attempts the in-memory ladder made on the held channel, which must be none.</summary>
        public int DownRetried => Volatile.Read(ref _downRetried);

        public int DownRedelivered => Volatile.Read(ref _downRedelivered);

        public TaskCompletionSource Voided { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Add(ConsumeContext<VoidProbe> context)
        {
            if (context.Message.Channel != "default")
            {
                Interlocked.Increment(ref _up);
                return;
            }

            Interlocked.Increment(ref _down);
            if (context.GetRetryAttempt() > 0)
                Interlocked.Increment(ref _downRetried);
            if (context.GetRedeliveryCount() > 0)
                Interlocked.Increment(ref _downRedelivered);
        }
    }

    private sealed class VoidConsumer(IPaymentChannels channels, Attempts attempts) : IConsumer<VoidProbe>
    {
        public async Task Consume(ConsumeContext<VoidProbe> context)
        {
            attempts.Add(context);
            await channels
                .For(context.Message.Channel)
                .VoidAsync(
                    new VoidRequest(PaymentIntentId.First(new OrderId(Guid.CreateVersion7())).Key, "psp_x"),
                    context.CancellationToken);

            attempts.Voided.TrySetResult();
        }
    }

    private sealed class StopObserver : IReceiveEndpointObserver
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

    private static IBusControl Bus(IPaymentChannels channels, Attempts attempts, StopObserver stops) =>
        MassTransit.Bus.Factory.CreateUsingInMemory(cfg =>
        {
            cfg.UseDelayedMessageScheduler();
            cfg.ReceiveEndpoint(
                Queue,
                e =>
                {
                    e.UseDelayedRedelivery(r => ProviderChannelRedelivery.Configure(r, Delay));
                    e.UseMessageRetry(r =>
                    {
                        r.Ignore<PaymentChannelCircuitOpenException>();
                        r.Immediate(Retries);
                    });
                    e.Consumer(() => new VoidConsumer(channels, attempts));
                    e.ConnectReceiveEndpointObserver(stops);
                });
        });

    [Fact]
    public async Task One_channels_open_circuit_holds_its_void_back_while_the_others_void_completes()
    {
        _down.Given(Request.Create().UsingPost()).RespondWith(Response.Create().WithStatusCode(503));
        _up
            .Given(Request.Create().UsingPost())
            .RespondWith(Response.Create().WithStatusCode(200).WithBody("{\"status\":\"voided\"}"));
        Dictionary<string, string?> settings = PaymentChannelsTests.Channel("default", _down.Urls[0]);
        PaymentChannelsTests.Merge(settings, PaymentChannelsTests.Channel("second", _up.Urls[0]));
        using ServiceProvider services = PaymentChannelsTests.Build(settings);
        IPaymentChannels channels = services.GetRequiredService<IPaymentChannels>();
        CancellationToken ct = TestContext.Current.CancellationToken;

        // Two calls, each an attempt and its retries, pass the breaker's minimum throughput and open it.
        for (int call = 0; call < 2; call++)
        {
            await Should.ThrowAsync<PaymentProviderUnavailableException>(() =>
                channels.For("default").VoidAsync(
                    new VoidRequest(PaymentIntentId.First(new OrderId(Guid.CreateVersion7())).Key, "psp_x"),
                    ct));
        }

        Attempts attempts = new();
        StopObserver stops = new();
        IBusControl bus = Bus(channels, attempts, stops);
        await BoundedBus.StartAsync(bus);
        try
        {
            ISendEndpoint endpoint = await bus.GetSendEndpoint(new Uri($"queue:{Queue}"));
            await endpoint.Send(new VoidProbe("default"), ct);
            await endpoint.Send(new VoidProbe("second"), ct);

            await attempts.Voided.Task.WaitAsync(Budget, ct);

            using CancellationTokenSource deadline = new(Budget);
            while (attempts.DownRedelivered < 1 && !deadline.IsCancellationRequested)
                await Task.Delay(TimeSpan.FromMilliseconds(50), ct);

            attempts.DownRedelivered.ShouldBeGreaterThan(0, "the held void comes back after the delay");
            attempts.DownRetried.ShouldBe(0, "a held void is redelivered, never run through the in-memory ladder");
            attempts.Up.ShouldBe(1, "the healthy channel's void completed on its first delivery");
            stops.Stopped.ShouldBeFalse("one channel's outage must not stop the endpoint the others use");
        }
        finally
        {
            await BoundedBus.StopAsync(bus);
        }
    }

    [Fact]
    public async Task A_fault_on_a_closed_circuit_keeps_the_in_memory_ladder()
    {
        _down.Given(Request.Create().UsingPost()).RespondWith(Response.Create().WithStatusCode(404));
        using ServiceProvider services = PaymentChannelsTests.Build(
            PaymentChannelsTests.Channel("default", _down.Urls[0]));
        IPaymentChannels channels = services.GetRequiredService<IPaymentChannels>();
        CancellationToken ct = TestContext.Current.CancellationToken;

        Attempts attempts = new();
        StopObserver stops = new();
        IBusControl bus = Bus(channels, attempts, stops);
        await BoundedBus.StartAsync(bus);
        try
        {
            ISendEndpoint endpoint = await bus.GetSendEndpoint(new Uri($"queue:{Queue}"));
            await endpoint.Send(new VoidProbe("default"), ct);

            // A 404 is not transient, so the circuit stays closed and the message runs its ladder.
            using CancellationTokenSource deadline = new(Budget);
            while (attempts.Down < Retries + 1 && !deadline.IsCancellationRequested)
                await Task.Delay(TimeSpan.FromMilliseconds(50), ct);
            await Task.Delay(Delay * 3, ct);

            attempts.Down.ShouldBe(Retries + 1, "the first delivery and every retry, and no redelivery after them");
        }
        finally
        {
            await BoundedBus.StopAsync(bus);
        }
    }
}
