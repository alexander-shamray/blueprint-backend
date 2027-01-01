using Common.Web;
using Polly;

namespace Web.Bff;

/// <summary>The budget of the assistant's own hops, named in one place (§9.7, ADR-154, ADR-365).</summary>
/// <remarks>Its own numbers, so the budget stays when a service and its hop go (ADR-454).</remarks>
public static class AssistantHop
{
    /// <summary>§9.7's outermost bound for these hops, never left at its default.</summary>
    public static readonly TimeSpan TotalRequestTimeout = TimeSpan.FromSeconds(5);

    /// <summary>HTTP retries after the first attempt, so the pipeline makes one more request than this.</summary>
    public const int MaxRetryAttempts = 2;

    public static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>The cap applied after jitter, which makes §9.7's budget a bound rather than a statistic.</summary>
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMilliseconds(300);

    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(1.4);

    public const double CircuitBreakerFailureRatio = 0.5;

    public const int CircuitBreakerMinimumThroughput = 10;

    public static readonly TimeSpan CircuitBreakerBreakDuration = TimeSpan.FromSeconds(15);

    /// <summary>One gRPC client on this budget, its credential in <typeparamref name="TCredential"/> (§11.5).</summary>
    public static IServiceCollection AddAssistantClient<TClient, TCredential>(
        this IServiceCollection services,
        string name,
        Uri address)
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

        return services;
    }
}
