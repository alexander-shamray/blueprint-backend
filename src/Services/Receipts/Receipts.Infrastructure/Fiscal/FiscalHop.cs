namespace Receipts.Infrastructure.Fiscal;

/// <summary>The fiscal channel call's budget, sized to a worker's leased rows (§9.7, ADR-357).</summary>
/// <remarks>A retry is safe, as the receipt's id keys the call. Public as <c>Program</c> is (§4.2).</remarks>
public static class FiscalHop
{
    /// <summary>The default fiscal channel's client, and the start of every other's.</summary>
    public const string ClientName = "receipts-fiscal-channel";

    /// <summary>One client a channel, so one's outage opens its own circuit and no other's.</summary>
    public static string ClientFor(string channel) =>
        channel == FiscalRoutes.Default ? ClientName : $"{ClientName}:{channel}";

    /// <summary>Above §9.7's band, as a third party's is: nothing waits on this hop, and the row backs off.</summary>
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(8);

    /// <summary>Retries after the first attempt, so one more request than this.</summary>
    public const int MaxRetryAttempts = 1;

    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    /// <summary>The bound on one jittered delay, of which <see cref="RetryDelay"/> is only the nominal.</summary>
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>A pass's batch of these ends inside <c>ReceiptClaims.LeaseSeconds</c>.</summary>
    public static readonly TimeSpan TotalRequestTimeout = TimeSpan.FromSeconds(19);

    /// <summary>Sized to a worker's call rate: a loop never reaches the endpoint default's hundred.</summary>
    public const int CircuitBreakerMinimumThroughput = 4;

    /// <summary>At least twice <see cref="AttemptTimeout"/>, which the library validates at startup.</summary>
    public static readonly TimeSpan CircuitBreakerSamplingDuration = TimeSpan.FromSeconds(60);

    /// <summary>An answer is a few short fields, so a larger one is refused unread.</summary>
    public const int MaxAnswerBytes = 16 * 1024;
}
