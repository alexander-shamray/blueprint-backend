using Polly.CircuitBreaker;

namespace Notifications.Infrastructure.Delivery;

/// <summary>What a send loop asks of a hop's breaker: whether to leave its rows unclaimed, and until when.</summary>
/// <remarks>The state alone never lapses, so the break's end is kept beside it (§9.7).</remarks>
internal sealed class BreakerPark(TimeProvider clock)
{
    private readonly CircuitBreakerStateProvider _state = new();

    // UTC ticks until which the breaker's break runs, or zero before a break is recorded.
    private long _parkedUntil;

    /// <summary>When the open breaker's break ends, or null while none is recorded.</summary>
    public DateTimeOffset? ParkedUntil
    {
        get
        {
            long ticks = Interlocked.Read(ref _parkedUntil);

            return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    /// <summary>Open until its break passes; then a pass claims, and its first send is the probe (§9.7).</summary>
    public bool IsOpen =>
        (_state.CircuitState is CircuitState.Open or CircuitState.Isolated) &&
        (ParkedUntil is not { } until || clock.GetUtcNow() < until);

    /// <summary>Follows the one breaker <paramref name="breaker"/> configures.</summary>
    public void Follow<TResult>(CircuitBreakerStrategyOptions<TResult> breaker)
    {
        breaker.StateProvider = _state;
        breaker.OnOpened = args =>
        {
            Interlocked.Exchange(ref _parkedUntil, (clock.GetUtcNow() + args.BreakDuration).UtcTicks);
            return ValueTask.CompletedTask;
        };
        breaker.OnHalfOpened = _ => Unpark();
        breaker.OnClosed = _ => Unpark();
    }

    private ValueTask Unpark()
    {
        Interlocked.Exchange(ref _parkedUntil, 0);
        return ValueTask.CompletedTask;
    }
}
