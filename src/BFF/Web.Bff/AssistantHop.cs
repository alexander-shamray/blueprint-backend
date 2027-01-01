namespace Web.Bff;

/// <summary>The assistant's own hops, sized in one place (§9.7, ADR-154, ADR-365).</summary>
public static class AssistantHop
{
    /// <summary>Its own numbers, so the budget stays when a service and its hop go (ADR-454).</summary>
    public static readonly HopBudget Budget = new(
        TotalRequestTimeout: TimeSpan.FromSeconds(5),
        MaxRetryAttempts: 2,
        RetryDelay: TimeSpan.FromMilliseconds(150),
        MaxRetryDelay: TimeSpan.FromMilliseconds(300),
        AttemptTimeout: TimeSpan.FromSeconds(1.4),
        CircuitBreakerFailureRatio: 0.5,
        CircuitBreakerMinimumThroughput: 10,
        CircuitBreakerBreakDuration: TimeSpan.FromSeconds(15));
}
