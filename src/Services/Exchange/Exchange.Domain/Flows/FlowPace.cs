namespace Exchange.Domain.Flows;

/// <summary>How often a flow is read (ADR-368).</summary>
/// <param name="Interval">Between two reads of what has changed.</param>
/// <param name="FullAt">When, in UTC, each day's read of everything falls due.</param>
/// <param name="AfterOutage">The outage after which everything is read again.</param>
public sealed record FlowPace(TimeSpan Interval, TimeOnly FullAt, TimeSpan AfterOutage)
{
    /// <summary>How long a flow that failed waits before it is tried again.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    /// <summary>How long after its last read a flow is reported: twice its interval, and no sooner than ten minutes, so
    /// that one failed page is not yet news.</summary>
    public TimeSpan StaleAfter
    {
        get
        {
            TimeSpan soonest = TimeSpan.FromMinutes(10);
            TimeSpan twice = Interval * 2;

            return twice > soonest ? twice : soonest;
        }
    }

    /// <summary>The latest moment at or before <paramref name="now"/> a day's full read fell due.</summary>
    public DateTimeOffset LastFullDue(DateTimeOffset now)
    {
        DateTime utc = now.UtcDateTime;
        DateTimeOffset today = new(DateOnly.FromDateTime(utc).ToDateTime(FullAt), TimeSpan.Zero);

        return today <= now ? today : today.AddDays(-1);
    }
}
