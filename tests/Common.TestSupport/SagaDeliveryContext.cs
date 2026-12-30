using System.Diagnostics.CodeAnalysis;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using MassTransit;
using MassTransit.Context;
using MassTransit.Scheduling;
using MassTransit.Serialization;

namespace Common.TestSupport;

/// <summary>What the saga sent, armed and cancelled while it took one message.</summary>
internal sealed class SagaDeliveryLog(string? instance) : IScheduleMessageProvider, ISendEndpointProvider,
    IPublishEndpointProvider
{
    public List<SagaSend> Sent { get; } = [];

    public List<SagaTimer> Armed { get; } = [];

    public List<Guid> Cancelled { get; } = [];

    public Task<ScheduledMessage<T>> ScheduleSend<T>(
        Uri destinationAddress,
        DateTime scheduledTime,
        T message,
        IPipe<SendContext<T>> pipe,
        CancellationToken cancellationToken)
        where T : class
    {
        Guid token = TokenFor(typeof(T));
        Armed.Add(new SagaTimer(token, message));

        return Task.FromResult<ScheduledMessage<T>>(
            new ScheduledMessageHandle<T>(token, scheduledTime, destinationAddress, message));
    }

    public Task CancelScheduledSend(Guid tokenId, CancellationToken cancellationToken)
    {
        Cancelled.Add(tokenId);

        return Task.CompletedTask;
    }

    public Task CancelScheduledSend(Uri destinationAddress, Guid tokenId, CancellationToken cancellationToken) =>
        CancelScheduledSend(tokenId, cancellationToken);

    public Task<ISendEndpoint> GetSendEndpoint(Uri address) =>
        Task.FromResult<ISendEndpoint>(new RecordingEndpoint(address.AbsolutePath, Sent));

    public Task<ISendEndpoint> GetPublishSendEndpoint<T>()
        where T : class =>
        Task.FromResult<ISendEndpoint>(new RecordingEndpoint(null, Sent));

    public ConnectHandle ConnectSendObserver(ISendObserver observer) => throw new NotSupportedException();

    public ConnectHandle ConnectPublishObserver(IPublishObserver observer) => throw new NotSupportedException();

    // Derived, so one situation reached two ways is one; and never the instance's own, since a machine that arms a
    // schedule while it takes that schedule's expiry tells the two apart by their tokens.
    private Guid TokenFor(Type message)
    {
        for (int generation = Armed.Count; ; generation++)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{message.FullName}#{generation}"));
            Guid token = new(hash.AsSpan(0, 16));

            if (instance?.Contains(token.ToString(), StringComparison.OrdinalIgnoreCase) is not true)
                return token;
        }
    }
}

/// <summary>A send endpoint that keeps what it is given.</summary>
internal sealed class RecordingEndpoint(string? queue, List<SagaSend> sent) : ISendEndpoint
{
    public Task Send<T>(T message, CancellationToken cancellationToken = default)
        where T : class =>
        Record(message);

    public Task Send<T>(T message, IPipe<SendContext<T>> pipe, CancellationToken cancellationToken = default)
        where T : class =>
        Record(message);

    public Task Send<T>(T message, IPipe<SendContext> pipe, CancellationToken cancellationToken = default)
        where T : class =>
        Record(message);

    public Task Send(object message, CancellationToken cancellationToken = default) => Record(message);

    public Task Send(object message, Type messageType, CancellationToken cancellationToken = default) =>
        Record(message);

    public Task Send(object message, IPipe<SendContext> pipe, CancellationToken cancellationToken = default) =>
        Record(message);

    public Task Send(
        object message,
        Type messageType,
        IPipe<SendContext> pipe,
        CancellationToken cancellationToken = default) =>
        Record(message);

    // An initialiser's values become a message only on a bus.
    public Task Send<T>(object values, CancellationToken cancellationToken = default)
        where T : class =>
        throw new NotSupportedException();

    public Task Send<T>(object values, IPipe<SendContext<T>> pipe, CancellationToken cancellationToken = default)
        where T : class =>
        throw new NotSupportedException();

    public Task Send<T>(object values, IPipe<SendContext> pipe, CancellationToken cancellationToken = default)
        where T : class =>
        throw new NotSupportedException();

    public ConnectHandle ConnectSendObserver(ISendObserver observer) => throw new NotSupportedException();

    private Task Record(object message)
    {
        sent.Add(new SagaSend(queue, message));

        return Task.CompletedTask;
    }
}

/// <summary>The receive half of a delivery: where a send goes, and nothing a transport would add.</summary>
internal sealed class SagaReceiveContext(SagaDeliveryLog log) : ReceiveContext
{
    public static readonly Uri Address = new("queue:saga");

    public Uri InputAddress => Address;

    public ISendEndpointProvider SendEndpointProvider => log;

    public IPublishEndpointProvider PublishEndpointProvider => log;

    public CancellationToken CancellationToken => CancellationToken.None;

    public TimeSpan ElapsedTime => TimeSpan.Zero;

    public ContentType ContentType => throw new NotSupportedException();

    public bool Redelivered => false;

    public Headers TransportHeaders { get; } = new DictionarySendHeaders();

    public Task ReceiveCompleted => Task.CompletedTask;

    public bool IsDelivered => false;

    public bool IsFaulted => false;

    public bool PublishFaults => false;

    public MessageBody Body => throw new NotSupportedException();

    public Task NotifyConsumed<T>(ConsumeContext<T> context, TimeSpan duration, string consumerType)
        where T : class =>
        Task.CompletedTask;

    public Task NotifyFaulted<T>(
        ConsumeContext<T> context,
        TimeSpan duration,
        string consumerType,
        Exception exception)
        where T : class =>
        Task.CompletedTask;

    public Task NotifyFaulted(Exception exception) => Task.CompletedTask;

    public void AddReceiveTask(Task task)
    {
    }

    public bool HasPayloadType(Type payloadType) => false;

    public bool TryGetPayload<T>([NotNullWhen(true)] out T? payload)
        where T : class
    {
        payload = null;

        return false;
    }

    public T GetOrAddPayload<T>(PayloadFactory<T> payloadFactory)
        where T : class =>
        payloadFactory();

    public T AddOrUpdatePayload<T>(PayloadFactory<T> addFactory, UpdatePayloadFactory<T> updateFactory)
        where T : class =>
        addFactory();
}

/// <summary>One message on its way into the saga, its scheduling token on the header MassTransit reads.</summary>
internal sealed class SagaDeliveryContext : BaseConsumeContext
{
    private readonly List<object> _payloads = [];

    private readonly object _message;

    public SagaDeliveryContext(object message, Guid? token, SagaDeliveryLog log)
        : base(new SagaReceiveContext(log), null!)
    {
        _message = message;
        DictionarySendHeaders headers = new();

        if (token is { } armed)
            headers.Set(MessageHeaders.SchedulingTokenId, armed);

        Headers = headers;
        _payloads.Add(new ConsumeMessageSchedulerContext(this, _ => new MessageScheduler(log, null!)));
    }

    public override Headers Headers { get; }

    public override Guid? MessageId { get; } = Guid.Empty;

    public override Guid? RequestId => null;

    public override Guid? CorrelationId => null;

    public override Guid? ConversationId => null;

    public override Guid? InitiatorId => null;

    public override DateTime? ExpirationTime => null;

    public override Uri SourceAddress => null!;

    public override Uri DestinationAddress => null!;

    public override Uri ResponseAddress => null!;

    public override Uri FaultAddress => null!;

    public override DateTime? SentTime => null;

    public override HostInfo Host => throw new NotSupportedException();

    public override IEnumerable<string> SupportedMessageTypes => [];

    public override Task ConsumeCompleted => Task.CompletedTask;

    public override bool HasMessageType(Type messageType) => messageType.IsInstanceOfType(_message);

    public override bool TryGetMessage<T>([NotNullWhen(true)] out ConsumeContext<T>? consumeContext)
    {
        consumeContext = _message is T typed ? new MessageConsumeContext<T>(this, typed) : null;

        return consumeContext is not null;
    }

    public override void AddConsumeTask(Task task)
    {
    }

    public override bool HasPayloadType(Type payloadType) => _payloads.Exists(payloadType.IsInstanceOfType);

    public override bool TryGetPayload<T>([NotNullWhen(true)] out T? payload)
        where T : class
    {
        payload = _payloads.OfType<T>().FirstOrDefault();

        return payload is not null;
    }

    public override T GetOrAddPayload<T>(PayloadFactory<T> payloadFactory)
    {
        if (TryGetPayload(out T? existing))
            return existing;

        T added = payloadFactory();
        _payloads.Add(added);

        return added;
    }

    public override T AddOrUpdatePayload<T>(PayloadFactory<T> addFactory, UpdatePayloadFactory<T> updateFactory)
    {
        T? existing = _payloads.OfType<T>().FirstOrDefault();
        T next = existing is null ? addFactory() : updateFactory(existing);

        if (existing is not null)
            _payloads.Remove(existing);

        _payloads.Add(next);

        return next;
    }
}
