using MassTransit;

namespace Ordering.TestSupport.Outbox;

/// <summary>Holds every publish, or send where connected as one, until released, and counts them.</summary>
/// <remarks>An observer on the bus, not a replaced <see cref="IPublishEndpoint"/>, so the host's own publish path
/// is the one measured.</remarks>
public sealed class PublishHold(int full) : IPublishObserver, ISendObserver
{
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _held;
    private int _most;
    private int _started;

    /// <summary>Completes once <c>full</c> publishes are held at once.</summary>
    public TaskCompletionSource Full { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Most
    {
        get
        {
            lock (_gate)
                return _most;
        }
    }

    /// <summary>How many were ever begun, held ones included.</summary>
    public int Started
    {
        get
        {
            lock (_gate)
                return _started;
        }
    }

    public void Release() => _released.TrySetResult();

    public Task PrePublish<T>(PublishContext<T> context)
        where T : class =>
        HoldAsync();

    public Task PostPublish<T>(PublishContext<T> context)
        where T : class =>
        Task.CompletedTask;

    public Task PublishFault<T>(PublishContext<T> context, Exception exception)
        where T : class =>
        Task.CompletedTask;

    public Task PreSend<T>(SendContext<T> context)
        where T : class =>
        HoldAsync();

    public Task PostSend<T>(SendContext<T> context)
        where T : class =>
        Task.CompletedTask;

    public Task SendFault<T>(SendContext<T> context, Exception exception)
        where T : class =>
        Task.CompletedTask;

    private async Task HoldAsync()
    {
        lock (_gate)
        {
            _started++;
            _most = Math.Max(_most, ++_held);

            if (_held >= full)
                Full.TrySetResult();
        }

        try
        {
            await _released.Task;
        }
        finally
        {
            lock (_gate)
                _held--;
        }
    }
}
