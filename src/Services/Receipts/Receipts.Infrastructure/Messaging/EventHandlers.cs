using System.Reflection;
using Common.Contracts;
using Common.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wolverine;
using Wolverine.Runtime;
using Wolverine.Runtime.Handlers;

namespace Receipts.Infrastructure.Messaging;

/// <summary>What Wolverine calls for one event: ADR-191's source check, the consumer, and parking at the last attempt.</summary>
/// <remarks>Registered by hand, so nothing is generated or compiled and the image carries no compiler.</remarks>
internal sealed class EventHandler<TEvent> : MessageHandler<TEvent>
    where TEvent : class, IIntegrationEvent
{
    // The type arguments bind to the template by position, not by name.
    private static readonly Action<ILogger, string, string?, string, Guid, Exception?> Refused =
        LoggerMessage.Define<string, string?, string, Guid>(
            LogLevel.Warning,
            new EventId(1, nameof(Refused)),
            "Refused {MessageType} from exchange {Exchange} on {Endpoint}, message {MessageId}: it is neither the " +
            "type's exchange nor the endpoint's own.");

    protected override async Task HandleAsync(TEvent message, MessageContext context, CancellationToken cancellation)
    {
        Envelope envelope = context.Envelope!;
        string endpoint = Parking.EndpointOf(envelope);

        await using AsyncServiceScope scope = context.Runtime.Services.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;

        try
        {
            string? exchange = ReceivedFrom.Exchange(envelope);

            if (exchange is null || !SourceExchange.Admits(exchange, Wire.ExchangeOf(typeof(TEvent)), endpoint))
            {
                Refused(
                    services.GetRequiredService<ILogger<EventHandler<TEvent>>>(),
                    typeof(TEvent).Name,
                    exchange,
                    endpoint,
                    envelope.Id,
                    null);
                await services.GetRequiredService<Parking>().SkipAsync(envelope, cancellation);
                return;
            }

            await services
                .GetRequiredService<EventConsumer<TEvent>>()
                .ConsumeAsync(message, envelope.Id, endpoint, cancellation);
        }
        catch (Exception failure) when (envelope.Attempts > RetryPolicy.RetryLimit &&
            !cancellation.IsCancellationRequested)
        {
            await services.GetRequiredService<Parking>().FailAsync(envelope, failure, cancellation);
        }
    }
}

/// <summary>Parks what no consumer here takes, or what could not be read.</summary>
internal sealed class UnhandledHandler : MessageHandler<Unhandled>
{
    protected override Task HandleAsync(Unhandled message, MessageContext context, CancellationToken cancellation)
    {
        Parking parking = context.Runtime.Services.GetRequiredService<Parking>();

        return message.Failure is null
            ? parking.SkipAsync(context.Envelope!, cancellation)
            : parking.FailAsync(context.Envelope!, message.Failure, cancellation);
    }
}

/// <summary>Moves a delivery to <c>&lt;queue&gt;_skipped</c> or <c>&lt;queue&gt;_error</c>, which §13.6 alerts on.</summary>
/// <remarks>
/// Through the exchange of that name. Wolverine's own move publishes to the queue through the default exchange, a write
/// that would let an account reach every queue and that ADR-036 grants none.
/// </remarks>
internal sealed class Parking(BrokerSends broker)
{
    private const int StackTraceLimit = 8192;

    public static string EndpointOf(Envelope envelope) => envelope.Destination!.Segments[^1];

    public Task SkipAsync(Envelope envelope, CancellationToken ct) =>
        MoveAsync(envelope, "_skipped", new() { ["MT-Reason"] = "dead-letter" }, ct);

    /// <summary>The headers <c>tools/dead-letters</c> and the error-queue runbook read, under MassTransit's names.</summary>
    public Task FailAsync(Envelope envelope, Exception failure, CancellationToken ct)
    {
        string stack = failure.StackTrace ?? "";

        return MoveAsync(
            envelope,
            "_error",
            new()
            {
                ["MT-Reason"] = "fault",
                ["MT-Fault-ExceptionType"] = failure.GetType().FullName,
                ["MT-Fault-Message"] = failure.Message,
                ["MT-Fault-StackTrace"] = stack[..Math.Min(stack.Length, StackTraceLimit)],
                ["MT-Fault-Timestamp"] = DateTimeOffset.UtcNow.ToString("O"),
                ["MT-Fault-InputAddress"] = envelope.Destination!.ToString(),
                ["MT-Fault-RetryCount"] = (envelope.Attempts - 1).ToString(
                    System.Globalization.CultureInfo.InvariantCulture)
            },
            ct);
    }

    private Task MoveAsync(
        Envelope envelope,
        string suffix,
        Dictionary<string, string?> headers,
        CancellationToken ct)
    {
        byte[] body = envelope.Data!;

        return broker.SendAsync(
            EndpointOf(envelope) + suffix,
            () =>
            {
                // The bytes as they came, so a replay is the message its publisher sent.
                Envelope copy = new()
                {
                    Id = envelope.Id,
                    CorrelationId = envelope.CorrelationId,
                    Data = body,
                    ContentType = "application/vnd.masstransit+json"
                };

                foreach ((string name, string? value) in headers)
                    copy.Headers[name] = value;

                return copy;
            },
            ct);
    }
}

/// <summary>The exchange a delivery came through, which ADR-191's check reads.</summary>
/// <remarks>
/// Wolverine keeps it on an internal type and hands it to no mapper and no handler, so this reads a member no release
/// promises to keep; a delivery it cannot be read from is refused.
/// </remarks>
internal static class ReceivedFrom
{
    private const string Member = "ReceivedExchange";

    private static readonly PropertyInfo? Property = typeof(Wolverine.RabbitMQ.Internal.RabbitMqTransport).Assembly
        .GetType("Wolverine.RabbitMQ.Internal.RabbitMqEnvelope")
        ?.GetProperty(Member, BindingFlags.Instance | BindingFlags.NonPublic);

    public static string? Exchange(Envelope envelope) =>
        Property?.DeclaringType?.IsInstanceOfType(envelope) == true ? (string?)Property.GetValue(envelope) : null;
}
