using System.Text.Json;
using System.Text.Json.Serialization;
using RabbitMQ.Client;
using Wolverine;
using Wolverine.RabbitMQ.Internal;
using Wolverine.Runtime;

namespace Receipts.Infrastructure.Messaging;

/// <summary>MassTransit's wire format on a queue that carries several message types.</summary>
/// <remarks>
/// Wolverine's own interop gives an endpoint one default type, since it reads no type from MassTransit's envelope. The
/// envelope names it, and the mapper sees the body before the type is settled, so this reads it there.
/// </remarks>
internal static class Wire
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    /// <summary>MassTransit's name for a message's exchange.</summary>
    public static string ExchangeOf(Type type) => $"{type.Namespace}:{type.Name}";

    public static RabbitMqEnvelopeMapper Incoming(
        IWolverineRuntime runtime,
        RabbitMqQueue queue,
        IEnumerable<Type> consumed)
    {
        var types = consumed.ToDictionary(t => $"urn:message:{ExchangeOf(t)}", StringComparer.Ordinal);

        RabbitMqEnvelopeMapper mapper = new(queue, runtime);
        mapper.InteropWithMassTransit();
        mapper.MapIncomingProperty(e => e.MessageType!, (envelope, _) => Read(envelope, types));
        return mapper;
    }

    public static RabbitMqEnvelopeMapper Outgoing(IWolverineRuntime runtime, RabbitMqEndpoint endpoint)
    {
        RabbitMqEnvelopeMapper mapper = new(endpoint, runtime);
        mapper.InteropWithMassTransit();

        // An inline endpoint sends transient messages, which a broker restart drops from a durable queue.
        mapper.MapOutgoingProperty(
            e => e.MessageType!,
            (envelope, properties) =>
            {
                properties.Persistent = true;
                properties.Type = envelope.MessageType;
            });
        return mapper;
    }

    // What cannot be read or has no consumer still reaches a handler, which parks it where MassTransit would: left to
    // Wolverine, the first goes to a queue through the default exchange and the second is acknowledged and dropped.
    private static void Read(Envelope envelope, Dictionary<string, Type> types)
    {
        try
        {
            using JsonDocument body = JsonDocument.Parse(envelope.Data);
            Type? type = body.RootElement
                .GetProperty("messageType")
                .EnumerateArray()
                .Select(urn => types.GetValueOrDefault(urn.GetString() ?? ""))
                .FirstOrDefault(t => t is not null);

            envelope.Message = type is null
                ? new Unhandled(null)
                : body.RootElement.GetProperty("message").Deserialize(type, Json) ??
                    throw new JsonException($"The envelope's {type.Name} is null.");
        }
        catch (Exception unreadable) when (unreadable is JsonException or KeyNotFoundException
            or InvalidOperationException or NotSupportedException)
        {
            envelope.Message = new Unhandled(unreadable);
        }

        envelope.MessageType = envelope.Message!.GetType().FullName;
    }
}

/// <summary>A delivery with no consumer here, or, with <paramref name="Failure"/>, one that could not be read.</summary>
internal sealed record Unhandled(Exception? Failure);
