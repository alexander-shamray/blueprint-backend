using System.Collections.Concurrent;

namespace Receipts.Infrastructure.Messaging;

/// <summary>§9.8's in-memory outbox: what a consumer sends, held until it has succeeded.</summary>
internal sealed class HeldSends
{
    private readonly ConcurrentQueue<(Uri Address, object Message)> _held = new();

    public IReadOnlyCollection<(Uri Address, object Message)> Pending => _held;

    public void Add(Uri address, object message) => _held.Enqueue((address, message));

    public async Task FlushAsync(BrokerSends broker, Guid correlationId, CancellationToken ct)
    {
        while (_held.TryDequeue(out (Uri Address, object Message) send))
        {
            var id = Guid.CreateVersion7();
            await broker.SendAsync(
                send.Address.AbsolutePath,
                () => new Wolverine.Envelope(send.Message)
                {
                    Id = id,
                    CorrelationId = correlationId.ToString(),
                    ConversationId = correlationId,
                    MessageType = send.Message.GetType().FullName
                },
                ct);
        }
    }
}
