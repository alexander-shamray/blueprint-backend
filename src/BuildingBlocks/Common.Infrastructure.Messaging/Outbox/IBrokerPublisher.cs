namespace Common.Infrastructure.Outbox;

/// <summary>What the dispatcher publishes a Broker row through where the service's transport is not MassTransit.</summary>
/// <remarks>It returns only once the broker has the message, since the row is then marked processed (§9.4).</remarks>
public interface IBrokerPublisher
{
    Task PublishAsync(object payload, Type type, Guid messageId, Guid correlationId, CancellationToken ct);
}
