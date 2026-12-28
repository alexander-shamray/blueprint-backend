using Notifications.Application.Push;
using Notifications.Infrastructure.Delivery;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;

namespace Notifications.Infrastructure.Push;

/// <summary>One hop's numbers, so both providers build one pipeline shape from their own budget.</summary>
internal sealed record PushHopBudget(
    TimeSpan AttemptTimeout,
    int MaxRetryAttempts,
    TimeSpan RetryDelay,
    TimeSpan MaxRetryDelay,
    TimeSpan TotalTimeout,
    double FailureRatio,
    int MinimumThroughput,
    TimeSpan SamplingDuration,
    TimeSpan BreakDuration);

/// <summary>A provider's budget as one pipeline, held by its singleton adapter so the breaker is the host's.</summary>
/// <remarks>
/// Built by hand in the standard handler's order, total, retry, breaker, attempt, since that handler retries a timed
/// out attempt and a push once started may be delivered; only one the provider took nothing in is retried (§9.7).
/// </remarks>
internal sealed class PushPipeline
{
    private readonly BreakerPark _park;

    public PushPipeline(string provider, PushHopBudget hop, PushMetrics metrics, TimeProvider clock)
    {
        _park = new BreakerPark(clock);

        CircuitBreakerStrategyOptions breaker = new()
        {
            // The credential's fault included, as a provider refusing all is met once a window; never a rejection or
            // a target's missing key, which speak for one message, so one customer's cannot park everybody's (ADR-388).
            ShouldHandle = new PredicateBuilder()
                .Handle<PushUnavailableException>(e =>
                    e.Cause is not (PushFault.Rejected or PushFault.TargetCredential))
                .Handle<TimeoutRejectedException>(),
            FailureRatio = hop.FailureRatio,
            MinimumThroughput = hop.MinimumThroughput,
            SamplingDuration = hop.SamplingDuration,
            BreakDuration = hop.BreakDuration
        };
        _park.Follow(breaker);

        Pipeline = new ResiliencePipelineBuilder { TimeProvider = clock }
            .AddTimeout(hop.TotalTimeout)
            .AddRetry(new RetryStrategyOptions
            {
                // A timeout escapes an attempt only before its request started; the adapter turns a later one into
                // an unconfirmed fault, which is never retried (§9.7).
                ShouldHandle = new PredicateBuilder()
                    .Handle<PushUnavailableException>(e => e.Cause == PushFault.Transient)
                    .Handle<TimeoutRejectedException>(),
                MaxRetryAttempts = hop.MaxRetryAttempts,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                Delay = hop.RetryDelay,
                MaxDelay = hop.MaxRetryDelay
            })
            .AddCircuitBreaker(breaker)
            .AddTimeout(new TimeoutStrategyOptions
            {
                Timeout = hop.AttemptTimeout,

                // Only Polly tells an attempt's own timeout from the total's, so an attempt's is counted here.
                OnTimeout = _ =>
                {
                    metrics.Unavailable(provider, PushFault.Transient);
                    return ValueTask.CompletedTask;
                }
            })
            .Build();
    }

    public ResiliencePipeline Pipeline { get; }

    /// <inheritdoc cref="BreakerPark.ParkedUntil"/>
    public DateTimeOffset? ParkedUntil => _park.ParkedUntil;

    /// <inheritdoc cref="BreakerPark.IsOpen"/>
    public bool IsOpen => _park.IsOpen;
}
