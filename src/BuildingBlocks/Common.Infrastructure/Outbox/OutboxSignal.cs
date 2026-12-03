using Common.Infrastructure.Switching;

namespace Common.Infrastructure.Outbox;

/// <summary>The dispatcher's wake: one request, however many commits raise it before a pass takes it
/// (ADR-228).</summary>
/// <remarks>A singleton of the host's container, never a static: two hosts in one process each wake their own
/// dispatcher. Losing a request loses no row, which <see cref="OutboxDispatcher.PollInterval"/>'s tick still
/// finds.</remarks>
public sealed class OutboxSignal : IPassWake
{
    private TaskCompletionSource _request = Pending();

    /// <inheritdoc />
    public Task Raised => Volatile.Read(ref _request).Task;

    /// <summary>Asks for a pass; a request already standing absorbs this one.</summary>
    public void Raise() => Volatile.Read(ref _request).TrySetResult();

    /// <inheritdoc />
    public void Take()
    {
        // A raise that races this lands on either request; the one it loses was made before the pass's claim.
        if (Volatile.Read(ref _request).Task.IsCompleted)
            Interlocked.Exchange(ref _request, Pending());
    }

    // Asynchronous continuations, so the commit that raises never runs the dispatcher's loop on its own thread.
    private static TaskCompletionSource Pending() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
