namespace Common.TestSupport;

/// <summary>Whether a disposed host is collected, which one still reachable never is.</summary>
public static class DisposedHost
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>Polled, as work the host started may take a moment to unwind after the dispose.</summary>
    public static async Task<bool> IsCollectedAsync(WeakReference host, CancellationToken ct)
    {
        long started = TimeProvider.System.GetTimestamp();

        while (host.IsAlive && TimeProvider.System.GetElapsedTime(started) < Patience)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
        }

        return !host.IsAlive;
    }
}
