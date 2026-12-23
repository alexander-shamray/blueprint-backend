namespace Exchange.Infrastructure.Erp;

/// <summary>The connector call's budget, sized to a worker's page (§9.7, ADR-368).</summary>
/// <remarks>A retry is safe, as each call here is a read or is keyed by its number. Public as <c>Program</c> is (§4.2).
/// </remarks>
public static class ErpHop
{
    public const string ClientName = "exchange-erp-connector";

    /// <summary>Above §9.7's band, as a third party's is: nothing waits on this hop, and an ERP may work a page out.
    /// </summary>
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Retries after the first attempt, so one more request than this.</summary>
    public const int MaxRetryAttempts = 1;

    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    /// <summary>The bound on one jittered delay, of which <see cref="RetryDelay"/> is only the nominal.</summary>
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan TotalRequestTimeout = TimeSpan.FromSeconds(43);

    /// <summary>Sized to a worker's call rate: a loop never reaches the library default's hundred.</summary>
    public const int CircuitBreakerMinimumThroughput = 4;

    /// <summary>At least twice <see cref="AttemptTimeout"/>, which the library validates at startup.</summary>
    public static readonly TimeSpan CircuitBreakerSamplingDuration = TimeSpan.FromSeconds(120);

    /// <summary>The circuit a call is on, its location's or else its route's, so that one whose calls fail stops no
    /// other's (ADR-370).</summary>
    public static string CircuitOf(Uri address)
    {
        const string locations = "/v1/locations/";
        string path = address.AbsolutePath;
        int at = path.LastIndexOf(locations, StringComparison.Ordinal);

        // A code cannot hold the slash a route's own key begins with.
        return at < 0 ? path[path.LastIndexOf('/')..] : path[(at + locations.Length)..].Split('/')[0];
    }

    /// <summary>Room for the protocol's largest page; a longer answer is refused unread.</summary>
    public const int MaxAnswerBytes = 4 * 1024 * 1024;
}
