namespace Common.Infrastructure.Switching;

/// <summary>A wake held as one request, however many raises come before a pass takes it (ADR-228).</summary>
/// <remarks>Abstract, so each worker waits on a type of its own and a container cannot hand one worker another's.
/// A singleton of the host's container, never a static: two hosts in one process each wake their own worker.
/// Losing a request loses no row, which the worker's tick still finds (ADR-228).</remarks>
public abstract class PassSignal : IPassWake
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

    // Asynchronous continuations, so the commit that raises never runs the worker's loop on its own thread.
    private static TaskCompletionSource Pending() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
