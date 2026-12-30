using Common.Contracts;
using Common.TestSupport;
using MassTransit;
using Xunit;

namespace Receipts.TestSupport;

/// <summary>A service on MassTransit beside the host under test, on the same broker.</summary>
public sealed class Neighbour : IAsyncDisposable
{
    private readonly IBusControl _bus;

    private Neighbour(IBusControl bus) => _bus = bus;

    public static async Task<Neighbour> StartAsync(
        ServiceFixture fixture,
        Action<IRabbitMqBusFactoryConfigurator>? configure = null)
    {
        IBusControl bus = Bus.Factory.CreateUsingRabbitMq(cfg =>
        {
            cfg.Host(new Uri(fixture.Broker));
            configure?.Invoke(cfg);
        });
        await BoundedBus.StartAsync(bus);
        return new Neighbour(bus);
    }

    /// <summary>Publishes as the event's owner would, its outbox row's id on the envelope (§9.1).</summary>
    public Task PublishAsync<T>(T message, CancellationToken ct)
        where T : class, IIntegrationEvent =>
        _bus.Publish(
            message,
            c =>
            {
                c.MessageId = message.MessageId;
                c.CorrelationId = message.CorrelationId;
            },
            ct);

    /// <summary>Sends <paramref name="message"/> to an exchange by name, whatever its type.</summary>
    public async Task SendAsync<T>(string exchange, T message, Guid messageId)
        where T : class
    {
        ISendEndpoint endpoint = await _bus.GetSendEndpoint(new Uri($"exchange:{exchange}"));
        await endpoint.Send(message, c => c.MessageId = messageId, TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync() => await BoundedBus.StopAsync(_bus);
}
