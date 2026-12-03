using Grpc.Core;

namespace Platform.Composite;

/// <summary>One call ADR-227 answers in process, as its caller holds it: its reply, its status, its limits.</summary>
/// <remarks>The caller's cancellation and the call's deadline end it for the caller at once and ask the owner
/// to stop, as the wire's client does without waiting for its server (ADR-227).</remarks>
internal sealed class InProcessCall : IDisposable
{
    // System.Threading.Timer's longest due time; a deadline beyond it is none.
    private static readonly TimeSpan LongestTimer = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    // The details Grpc.Net.Client gives the same three endings, which a caller may log.
    private const string CancelledDetail = "Call canceled by the client.";
    private const string DisposedDetail = "gRPC call disposed.";
    private const string IncompleteStatus = "Unable to get the status because the call is not complete.";
    private const string IncompleteTrailers =
        "Can't get the call trailers because the call has not completed successfully.";

    private readonly TaskCompletionSource<ReadOnlyMemory<byte>> _reply =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly TaskCompletionSource<Metadata> _headers =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationTokenRegistration _cancelled;
    private readonly Timer? _expiry;
    private Ending? _ending;

    public InProcessCall(CallOptions options)
    {
        Deadline = options.Deadline?.ToUniversalTime() ?? DateTime.MaxValue;
        Cancellation = _stop.Token;

        _cancelled = options.CancellationToken.UnsafeRegister(
            static call => ((InProcessCall)call!).Abandon(new Status(StatusCode.Cancelled, CancelledDetail)),
            this);

        TimeSpan left = Deadline - DateTime.UtcNow;
        if (left <= TimeSpan.Zero)
            Expire(this);
        else if (left <= LongestTimer)
            _expiry = new Timer(Expire, this, left, Timeout.InfiniteTimeSpan);

        // Ended while it was being built, so TryEnd released what was not yet there to release.
        if (Ended)
        {
            _expiry?.Dispose();
            _cancelled.Unregister();
        }
    }

    public DateTime Deadline { get; }

    /// <summary>Asks the owner to stop: the caller's cancellation, the deadline, or a caller that let go.</summary>
    public CancellationToken Cancellation { get; }

    public bool Ended => Volatile.Read(ref _ending) is not null;

    public Task<ReadOnlyMemory<byte>> Reply => _reply.Task;

    public Task<Metadata> Headers => _headers.Task;

    public Status Status =>
        Volatile.Read(ref _ending)?.Status ?? throw new InvalidOperationException(IncompleteStatus);

    public Metadata Trailers =>
        Volatile.Read(ref _ending)?.Trailers ?? throw new InvalidOperationException(IncompleteTrailers);

    public bool TrySendHeaders(Metadata headers) => !Ended && _headers.TrySetResult(headers);

    public void Succeed(ReadOnlyMemory<byte> reply, Metadata trailers)
    {
        if (TryEnd(Status.DefaultSuccess, trailers))
        {
            _headers.TrySetResult([]);
            _reply.TrySetResult(reply);
        }
    }

    /// <summary>Ends the call with a status its owner gave, which a caller reads as it reads the wire's.</summary>
    public void Fail(Status status, Metadata trailers)
    {
        if (TryEnd(status, trailers))
        {
            _headers.TrySetResult([]);
            _reply.TrySetException(new RpcException(status, trailers));
        }
    }

    /// <summary>Releases what the owner's work held, once that work is over.</summary>
    public void Release() => _stop.Dispose();

    public void Dispose() => Abandon(new Status(StatusCode.Cancelled, DisposedDetail));

    private static void Expire(object? call) =>
        ((InProcessCall)call!).Abandon(new Status(StatusCode.DeadlineExceeded, string.Empty));

    // The caller's side ending the call, with the owner's answer no longer wanted.
    private void Abandon(Status status)
    {
        if (!TryEnd(status, []))
            return;

        RpcException ended = new(status);
        _headers.TrySetException(ended);
        _reply.TrySetException(ended);

        // Observed here, since a caller that awaits one of the two leaves the other to the finaliser.
        _ = _headers.Task.Exception;
        _ = _reply.Task.Exception;

        // Off this thread, which may be a timer's: a callback of the owner's that threw would end the process.
        try
        {
            _ = _stop.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // The owner finished first, and has nothing left to stop.
        }
    }

    private bool TryEnd(Status status, Metadata trailers)
    {
        if (Interlocked.CompareExchange(ref _ending, new Ending(status, trailers), null) is not null)
            return false;

        _expiry?.Dispose();
        _cancelled.Unregister();

        return true;
    }

    private sealed record Ending(Status Status, Metadata Trailers);
}
