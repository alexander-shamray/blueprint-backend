namespace Ordering.Infrastructure.Pricing;

/// <summary>The pricing service call's budget, which a customer's request waits on (§9.7, ADR-347).</summary>
/// <remarks>A retry is safe: a quote has no effect, and the order's id keys the rest (ADR-352). Public as
/// <c>Program</c> is (§4.2).</remarks>
public static class ExternalPricingHop
{
    public const string ClientName = "ordering-pricing-service";

    /// <summary>The same timeouts and retries under a circuit of its own, for the calls a worker makes (ADR-352).
    /// </summary>
    public const string SettlementClientName = "ordering-pricing-settlement";

    /// <summary>The same budget under a circuit of its own, for a quote asked for by nobody the platform knows as a
    /// customer (ADR-429).</summary>
    public const string VisitorClientName = "ordering-pricing-visitors";

    /// <summary>The name the resilience options are filed under, so the pipeline can be read back (§9.7).</summary>
    public const string ResilienceOptionsName = $"{ClientName}-standard";

    /// <summary>Every attempt and the waits between them, inside §9.7's band though the peer is a third party.
    /// </summary>
    public static readonly TimeSpan TotalRequestTimeout = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(1.4);

    /// <summary>Retries after the first attempt, so one more request than this.</summary>
    public const int MaxRetryAttempts = 2;

    public static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>The bound on one jittered delay, of which <see cref="RetryDelay"/> is only the nominal.</summary>
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMilliseconds(300);

    public const double CircuitBreakerFailureRatio = 0.5;

    public const int CircuitBreakerMinimumThroughput = 10;

    public static readonly TimeSpan CircuitBreakerBreakDuration = TimeSpan.FromSeconds(15);

    /// <summary>Sized to a worker's call rate, which may never reach the figure above (§9.7).</summary>
    public const int SettlementMinimumThroughput = 4;

    public static readonly TimeSpan SettlementSamplingDuration = TimeSpan.FromSeconds(60);

    /// <summary>Such quotes one replica has open at once, repeats and waits included; one more is answered at once as
    /// a service that is down (ADR-429).</summary>
    public const int VisitorMaxConcurrentCalls = 20;

    /// <summary>Room for every charge and discount below, so a larger answer is refused unread.</summary>
    public const int MaxAnswerBytes = 128 * 1024;

    public const int MaxCharges = 20;

    public const int MaxDiscounts = 200;

    /// <summary>How long the worker goes on with one commit or one release before it leaves it to a person (ADR-352).
    /// </summary>
    public static readonly TimeSpan GiveUpAge = TimeSpan.FromDays(1);
}
