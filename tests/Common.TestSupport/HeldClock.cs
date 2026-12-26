namespace Common.TestSupport;

/// <summary>A clock whose timers fire only when the test says, so a worker's tick is the test's (ADR-228).</summary>
public sealed class HeldClock : TimeProvider
{
    private readonly List<Action> _timers = [];
    private long _advanced;

    public override long GetTimestamp() => base.GetTimestamp() + Interlocked.Read(ref _advanced);

    /// <summary>Moves the elapsed time on without firing a timer, so a wait read from it is the test's too.</summary>
    public void Advance(TimeSpan by) =>
        Interlocked.Add(ref _advanced, (long)(by.TotalSeconds * TimestampFrequency));

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        lock (_timers)
            _timers.Add(() => callback(state));

        return new Held();
    }

    public void Tick()
    {
        Action[] timers;

        lock (_timers)
            timers = [.. _timers];

        foreach (Action timer in timers)
            timer();
    }

    private sealed class Held : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
