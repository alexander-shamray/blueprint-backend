namespace Common.Application;

/// <summary>How long §8.5's Redis entries survive, in one place so the marker's retention reads it.</summary>
public static class IdempotencyRetention
{
    /// <summary>Every entry expires, completed or not, so this bounds §8.5's Redis guarantee.</summary>
    /// <remarks>A completed entry's life from its claim; one still in flight lives only the lease (ADR-219).</remarks>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>How long a claim nobody completes or releases holds its key, a dead process's included.</summary>
    /// <remarks>Above §9.7's request deadline and far below <see cref="Window"/>, as tests hold it (ADR-219).</remarks>
    public static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(2);

    /// <summary>The least marker retention, read by <c>RetentionPolicy</c> rather than restated.</summary>
    /// <remarks>Bounds the guarantee's length, not its truth: the purge asks the claim (ADR-039).</remarks>
    public static TimeSpan MarkerFloor => Window;
}
