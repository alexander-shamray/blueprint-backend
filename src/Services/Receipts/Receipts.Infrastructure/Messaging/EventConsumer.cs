using Common.Application;
using Common.Contracts;
using Common.Infrastructure.Inbox;
using Common.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Receipts.Infrastructure.Messaging;

/// <summary>What ADR-017's rule finds a consumer by, since Wolverine registers no handler in the container.</summary>
internal interface IEventConsumer;

/// <summary>§9.8's nesting for one event: §9.5's inbox around the handlers and the sends they held.</summary>
internal sealed class EventConsumer<TEvent>(
    IEnumerable<IIntegrationEventHandler<TEvent>> handlers,
    DbContext db,
    HeldSends sends,
    BrokerSends broker,
    MessagingMetrics metrics,
    TimeProvider clock,
    ILogger<EventConsumer<TEvent>> log) : IEventConsumer
    where TEvent : class, IIntegrationEvent
{
    // The type arguments bind to the template by position, not by name.
    private static readonly Action<ILogger, string, Guid, string, Exception?> Suppressed =
        LoggerMessage.Define<string, Guid, string>(
            LogLevel.Debug,
            new EventId(1, nameof(Suppressed)),
            "Inbox dropped {MessageType} {MessageId} on {Endpoint}: already recorded as handled.");

    public async Task ConsumeAsync(TEvent message, Guid messageId, string endpoint, CancellationToken ct)
    {
        if (await db.Set<InboxMessage>().AnyAsync(m => m.MessageId == messageId && m.Endpoint == endpoint, ct))
        {
            metrics.Suppressed(typeof(TEvent).Name, endpoint);
            Suppressed(log, typeof(TEvent).Name, messageId, endpoint, null);
            return;
        }

        metrics.Delivered(typeof(TEvent).Name, clock.GetUtcNow() - message.OccurredAt);

        // Zero handlers throws, since an ack would let the inbox drop the message for good (§9.4, §9.5).
        IIntegrationEventHandler<TEvent>[] resolved = [.. handlers];

        if (resolved.Length == 0)
        {
            throw new InvalidOperationException(
                $"No IIntegrationEventHandler<{typeof(TEvent).Name}> is registered, " +
                $"but {typeof(TEvent).Name} is bound on this endpoint. Check the §6.2 scan.");
        }

        // Sequential: two handlers writing one read table in parallel can deadlock.
        foreach (IIntegrationEventHandler<TEvent> handler in resolved)
            await handler.HandleAsync(message, ct);

        await sends.FlushAsync(broker, message.CorrelationId, ct);

        // After the flush, and after §6.3's retry has cleared the tracker, which would take a staged row with it.
        db.Set<InboxMessage>().Add(new InboxMessage(messageId, endpoint, clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
    }
}
