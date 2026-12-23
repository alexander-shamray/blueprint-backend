namespace Exchange.Infrastructure.Neighbours;

/// <summary>The budget of a call to Catalog or Inventory, whose imports may take a whole request's deadline.</summary>
/// <remarks>Above §9.7's band, though both are peers: a worker's page waits on it and no request does (ADR-368). A
/// retry is safe, as every route called is a read or convergent (ADR-058).</remarks>
public static class NeighbourHop
{
    public const string CatalogClient = "exchange-catalog-imports";

    public const string InventoryClient = "exchange-inventory-imports";

    /// <summary>Past the callee's own deadline, so its answer is read rather than raced.</summary>
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(22);

    /// <summary>Retries after the first attempt, so one more request than this.</summary>
    public const int MaxRetryAttempts = 1;

    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    /// <summary>The bound on one jittered delay, of which <see cref="RetryDelay"/> is only the nominal.</summary>
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan TotalRequestTimeout = TimeSpan.FromSeconds(47);

    /// <summary>Sized to a worker's call rate, as <see cref="Erp.ErpHop"/>'s is.</summary>
    public const int CircuitBreakerMinimumThroughput = 4;

    /// <summary>At least twice <see cref="AttemptTimeout"/>, which the library validates at startup.</summary>
    public static readonly TimeSpan CircuitBreakerSamplingDuration = TimeSpan.FromSeconds(120);

    /// <summary>Room for an answer about every record of the largest call.</summary>
    public const int MaxAnswerBytes = 4 * 1024 * 1024;
}
