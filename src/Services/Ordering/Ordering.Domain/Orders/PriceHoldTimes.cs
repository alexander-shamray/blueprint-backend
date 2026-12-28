namespace Ordering.Domain.Orders;

/// <summary>When each wait of an unpaid order ends, none past the order's limit.</summary>
/// <remarks>Null where too little is left to begin the wait, and the order is out of time.</remarks>
public static class PriceHoldTimes
{
    /// <summary>Less than this is no time to pay in, nor to answer in.</summary>
    private static readonly TimeSpan ShortestWait = TimeSpan.FromMinutes(1);

    /// <summary>The same prices held for longer.</summary>
    public static DateTimeOffset? Extension(DateTimeOffset now, TimeSpan window, DateTimeOffset limit) =>
        End(now, window, limit, ShortestWait);

    /// <summary>The customer's time to answer, which leaves whoever agrees last the minimum window to pay.</summary>
    public static DateTimeOffset? Proposal(DateTimeOffset now, TimeSpan consent, DateTimeOffset limit) =>
        End(now, consent, limit - PriceHoldRules.MinimumWindow, ShortestWait);

    /// <summary>The time to pay a new price.</summary>
    public static DateTimeOffset? NewWindow(DateTimeOffset now, TimeSpan window, DateTimeOffset limit) =>
        End(now, window, limit, PriceHoldRules.MinimumWindow);

    private static DateTimeOffset? End(DateTimeOffset now, TimeSpan wait, DateTimeOffset latest, TimeSpan shortest)
    {
        DateTimeOffset end = now + wait < latest ? now + wait : latest;

        return end - now < shortest ? null : end;
    }
}
