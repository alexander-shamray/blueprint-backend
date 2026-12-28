using Notifications.Application.Mail;
using Notifications.Infrastructure.Delivery;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;

namespace Notifications.Infrastructure.Mail;

/// <summary><see cref="MailHop"/>'s budget as one pipeline, a singleton so the breaker's state is the host's.</summary>
/// <remarks>
/// Built by hand because SMTP is no <c>HttpClient</c>, in the standard handler's order: total, retry, breaker,
/// attempt (§9.7). Polly is the engine under that handler too, so the two hops fail alike.
/// </remarks>
internal sealed class MailPipeline
{
    private readonly BreakerPark _park;

    public MailPipeline(MailMetrics metrics, TimeProvider clock)
    {
        _park = new BreakerPark(clock);

        CircuitBreakerStrategyOptions breaker = new()
        {
            // Every fault, the refusals that are decisions included, as a relay refusing all is met once a window;
            // never one mailbox declined for now, so one customer's cannot park everybody's.
            ShouldHandle = new PredicateBuilder()
                .Handle<MailUnavailableException>(e => !e.OfRecipient)
                .Handle<TimeoutRejectedException>(),
            FailureRatio = MailHop.CircuitBreakerFailureRatio,
            MinimumThroughput = MailHop.CircuitBreakerMinimumThroughput,
            SamplingDuration = MailHop.CircuitBreakerSamplingDuration,
            BreakDuration = MailHop.CircuitBreakerBreakDuration
        };
        _park.Follow(breaker);

        Pipeline = new ResiliencePipelineBuilder { TimeProvider = clock }
            .AddTimeout(MailHop.TotalTimeout)
            .AddRetry(new RetryStrategyOptions
            {
                // Only an attempt the relay never took the message in: a retry after that could send it twice (§9.7).
                ShouldHandle = new PredicateBuilder()
                    .Handle<MailUnavailableException>(e => e.Cause == MailFault.Transient)
                    .Handle<TimeoutRejectedException>(),
                MaxRetryAttempts = MailHop.MaxRetryAttempts,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                Delay = MailHop.RetryDelay,
                MaxDelay = MailHop.MaxRetryDelay
            })
            .AddCircuitBreaker(breaker)
            .AddTimeout(new TimeoutStrategyOptions
            {
                Timeout = MailHop.AttemptTimeout,

                // Only Polly tells an attempt's own timeout from the total's, so an attempt's is counted here.
                OnTimeout = _ =>
                {
                    metrics.Unavailable(MailFault.Transient);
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
