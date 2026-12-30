using System.Diagnostics;
using Common.Infrastructure.Outbox;
using RabbitMQ.Client.Exceptions;
using Wolverine;
using Wolverine.RabbitMQ.Internal;
using Wolverine.Runtime;
using Wolverine.Transports.Sending;

namespace Receipts.Infrastructure.Messaging;

/// <summary>Sends to an exchange and returns once the broker has confirmed it.</summary>
/// <remarks>
/// Not <c>IMessageBus</c>: it takes no message id, which §9.1 has the outbox row choose, and its inline agent retries a
/// failed send in memory and returns as if it had gone, so §9.4's row would be marked processed.
/// </remarks>
internal sealed class BrokerSends(IWolverineRuntime runtime, BusStarter bus) : IBrokerPublisher
{
    private static readonly TimeSpan Reconnecting = TimeSpan.FromMilliseconds(250);

    // Wolverine's sender takes no token, so a confirmation lost with its channel would hold the caller for good.
    private static readonly TimeSpan ConfirmedWithin = TimeSpan.FromSeconds(30);

    public Task PublishAsync(object payload, Type type, Guid messageId, Guid correlationId, CancellationToken ct) =>
        SendAsync(
            Wire.ExchangeOf(type),
            () => new Envelope(payload)
            {
                Id = messageId,
                CorrelationId = correlationId.ToString(),
                ConversationId = correlationId,
                MessageType = type.FullName
            },
            ct);

    /// <summary>Sends to <paramref name="exchange"/>, waiting out a lost connection until the token ends.</summary>
    /// <param name="message">Builds the envelope anew for each attempt, since a sent one is written to.</param>
    public async Task SendAsync(string exchange, Func<Envelope> message, CancellationToken ct)
    {
        await bus.Started.WaitAsync(ct);

        InlineSendingAgent agent = (InlineSendingAgent)runtime.Endpoints.GetOrBuildSendingAgent(
            new Uri($"rabbitmq://exchange/{exchange}"),
            endpoint =>
            {
                RabbitMqEndpoint target = (RabbitMqEndpoint)endpoint;
                target.EnvelopeMapper = Wire.Outgoing(runtime, target);
            });

        while (true)
        {
            Envelope envelope = message();
            envelope.Destination = agent.Destination;
            envelope.ParentId = Activity.Current?.Id;

            if (envelope.Message is not null)
            {
                envelope.Serializer = agent.Endpoint.DefaultSerializer;
                envelope.ContentType = envelope.Serializer!.ContentType;
            }

            try
            {
                // The sender and not the agent, whose retry block swallows the failure.
                await agent.Sender.SendAsync(envelope).AsTask().WaitAsync(ConfirmedWithin, ct);
                return;
            }
            catch (Exception failure)
            {
                // A second copy of what was in fact sent carries the same id, which the receiver's inbox drops (§9.5).
                if (failure is not (AlreadyClosedException or TimeoutException) && await bus.IsConnectedAsync(ct))
                    throw;

                // As MassTransit's publish waits for its connection, so an outage costs a row no attempt (§9.4).
                await Task.Delay(Reconnecting, ct);
            }
        }
    }
}
