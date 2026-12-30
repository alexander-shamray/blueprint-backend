namespace Receipts.Infrastructure.Messaging;

/// <summary>§9.8's retry policy, the ladder every receive endpoint applies unless it says otherwise.</summary>
/// <remarks>In-memory retries of one delivery, not redeliveries, so the delivery stays locked (§9.8).</remarks>
internal static class RetryPolicy
{
    /// <summary>Retries after the first attempt, so the endpoint makes one more attempt than this.</summary>
    public const int RetryLimit = 5;

    /// <summary>The first interval, before any doubling.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(1);

    /// <summary>The ceiling the ladder climbs towards, not reached within <see cref="RetryLimit"/> retries.</summary>
    public static readonly TimeSpan MaxInterval = TimeSpan.FromMinutes(1);

    /// <summary>What each interval adds on top of the doubling.</summary>
    public static readonly TimeSpan IntervalDelta = TimeSpan.FromSeconds(2);

    /// <summary>MassTransit's exponential ladder at its middle, as Wolverine takes delays and no formula.</summary>
    public static TimeSpan[] Standard { get; } =
    [
        .. Enumerable.Range(0, RetryLimit).Select(n =>
            TimeSpan.FromTicks(Math.Min((MinInterval + (IntervalDelta * (1 << n))).Ticks, MaxInterval.Ticks)))
    ];
}
