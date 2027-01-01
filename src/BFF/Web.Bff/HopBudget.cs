using Common.Web;
using Polly;

namespace Web.Bff;

/// <summary>What one hop may spend (§9.7), and the gRPC client that spends it.</summary>
/// <param name="TotalRequestTimeout">The outermost bound, never left at its default.</param>
/// <param name="MaxRetryAttempts">After the first attempt, so the pipeline makes one more request than this.</param>
/// <param name="MaxRetryDelay">Applied after jitter, which makes the budget a bound rather than a statistic.</param>
public sealed record HopBudget(
    TimeSpan TotalRequestTimeout,
    int MaxRetryAttempts,
    TimeSpan RetryDelay,
    TimeSpan MaxRetryDelay,
    TimeSpan AttemptTimeout,
    double CircuitBreakerFailureRatio,
    int CircuitBreakerMinimumThroughput,
    TimeSpan CircuitBreakerBreakDuration)
{
    /// <summary>One client on this budget, its credential in <typeparamref name="TCredential"/> (§11.5).</summary>
    public IHttpClientBuilder AddClient<TClient, TCredential>(IServiceCollection services, string name, Uri address)
        where TClient : class
        where TCredential : DelegatingHandler
    {
        // A local rather than one chain, because AddStandardResilienceHandler returns a different builder (§9.7).
        IHttpClientBuilder client = services.AddGrpcClient<TClient>(name, o => o.Address = address);

        // Resilience first, so it sits outermost and the credential handler inside runs once per attempt (§9.7).
        client.AddStandardResilienceHandler(options =>
        {
            options.TotalRequestTimeout.Timeout = TotalRequestTimeout;

            options.Retry.MaxRetryAttempts = MaxRetryAttempts;
            options.Retry.BackoffType = DelayBackoffType.Exponential;
            options.Retry.UseJitter = true;
            options.Retry.Delay = RetryDelay;
            options.Retry.MaxDelay = MaxRetryDelay;

            options.AttemptTimeout.Timeout = AttemptTimeout;

            options.CircuitBreaker.FailureRatio = CircuitBreakerFailureRatio;
            options.CircuitBreaker.MinimumThroughput = CircuitBreakerMinimumThroughput;
            options.CircuitBreaker.BreakDuration = CircuitBreakerBreakDuration;
        });

        client.AddHttpMessageHandler<TCredential>();

        // §10.4's outbound half, as on the pricing hop; Program.cs registers the handler itself.
        client.AddHttpMessageHandler<CorrelationIdHandler>();

        return client;
    }
}
