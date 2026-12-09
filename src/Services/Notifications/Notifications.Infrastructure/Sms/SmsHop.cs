using System.Net;

namespace Notifications.Infrastructure.Sms;

/// <summary>The SMS provider call's budget, sized to a worker's leased row (§9.7).</summary>
/// <remarks>
/// The relay's numbers, as both are third parties a notice waits on. A retry is safe here, since the notice's id is
/// the message's (ADR-270). Public for the reason <c>Program</c> is (§4.2).
/// </remarks>
public static class SmsHop
{
    /// <summary>Explicit rather than the typed client's type name, so the pipeline can be read back by it.</summary>
    public const string ClientName = "sms-provider";

    /// <summary>The name the resilience options are filed under (§9.7).</summary>
    public const string ResilienceOptionsName = $"{ClientName}-standard";

    /// <summary>The second provider's client, on these figures behind a breaker of its own (ADR-295).</summary>
    public const string FallbackClientName = "sms-fallback";

    public const string FallbackResilienceOptionsName = $"{FallbackClientName}-standard";

    /// <summary>Above §9.7's band, as a third party's is: nothing waits on this hop, and the row backs off.</summary>
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(8);

    /// <summary>Retries after the first attempt, so one more request than this.</summary>
    public const int MaxRetryAttempts = 1;

    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    /// <summary>The bound on one jittered delay, of which <see cref="RetryDelay"/> is only the nominal.</summary>
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>Below the send worker's lease, the budget §9.7 sizes this hop to.</summary>
    public static readonly TimeSpan TotalRequestTimeout = TimeSpan.FromSeconds(19);

    public const double CircuitBreakerFailureRatio = 0.5;

    /// <summary>Sized to a worker's call rate: two transiently failed sends open it; a hundred never would.</summary>
    public const int CircuitBreakerMinimumThroughput = 4;

    public static readonly TimeSpan CircuitBreakerSamplingDuration = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan CircuitBreakerBreakDuration = TimeSpan.FromSeconds(30);

    /// <summary>An answer is one short field, so a larger one is refused unread.</summary>
    public const int MaxAnswerBytes = 16 * 1024;

    /// <summary>A status the protocol gives the request's operation, which the breaker does not count.</summary>
    internal static bool IsAnswer(HttpResponseMessage response) =>
        response.RequestMessage?.Method == HttpMethod.Get
            ? response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed
            : response.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.UnprocessableEntity;
}
