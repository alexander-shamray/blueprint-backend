using System.Collections.Concurrent;
using MassTransit;

namespace Common.TestSupport;

/// <summary>Counts each message's faults: a ladder reports one when it is spent, an exclusion at once.</summary>
/// <remarks>Bus-wide, since MassTransit constructs a fresh consumer per delivery.</remarks>
public sealed class FaultCountingObserver : IConsumeObserver
{
    private readonly ConcurrentDictionary<Guid, int> _faults = new();
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _entered = new();

    public Task PreConsume<T>(ConsumeContext<T> context)
        where T : class
    {
        Entry(context.MessageId ?? Guid.Empty).TrySetResult();
        return Task.CompletedTask;
    }

    public Task PostConsume<T>(ConsumeContext<T> context)
        where T : class => Task.CompletedTask;

    public Task ConsumeFault<T>(ConsumeContext<T> context, Exception exception)
        where T : class
    {
        _faults.AddOrUpdate(context.MessageId ?? Guid.Empty, 1, static (_, count) => count + 1);
        return Task.CompletedTask;
    }

    public int FaultsFor(Guid messageId) => _faults.GetValueOrDefault(messageId);

    /// <summary>Completes once a consumer is entered for <paramref name="messageId"/>.</summary>
    public Task Entered(Guid messageId) => Entry(messageId).Task;

    private TaskCompletionSource Entry(Guid messageId) =>
        _entered.GetOrAdd(
            messageId,
            static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
}
