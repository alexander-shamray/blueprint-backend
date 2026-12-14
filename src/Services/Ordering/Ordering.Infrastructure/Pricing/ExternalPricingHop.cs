namespace Ordering.Infrastructure.Pricing;

/// <summary>The pricing service call's budget, which a customer's request waits on (§9.7, ADR-347).</summary>
/// <remarks>A retry is safe: a quote has no effect, and the order's id keys the rest (ADR-351). Public as
/// <c>Program</c> is (§4.2).</remarks>
public static class ExternalPricingHop
{
    public const string ClientName = "ordering-pricing-service";

    /// <summary>The same timeouts and retries under a circuit of its own, for the calls a worker makes (ADR-351).
    /// </summary>
    public const string SettlementClientName = "ordering-pricing-settlement";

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

    /// <summary>Sized to a worker's slowest pace, one row backing off, which never reaches the figure above (§9.7).
    /// </summary>
    public const int SettlementMinimumThroughput = 4;

    public static readonly TimeSpan SettlementSamplingDuration = TimeSpan.FromSeconds(60);

    /// <summary>Room for every charge and discount below, so a larger answer is refused unread.</summary>
    public const int MaxAnswerBytes = 128 * 1024;

    public const int MaxCharges = 20;

    public const int MaxDiscounts = 200;

    /// <summary>How long the worker goes on with one commit or one release before it leaves it to a person (ADR-351).
    /// </summary>
    public static readonly TimeSpan GiveUpAge = TimeSpan.FromDays(1);
}
