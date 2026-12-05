using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Payments.Api.Endpoints;

/// <summary>ADR-245's budget for a channel's signed deliveries, one fixed window a configured channel.</summary>
/// <remarks>
/// ADR-245: taken only once the channel's signature has admitted a request, so a caller without the secret cannot
/// spend it, and only a configured name reaches it, so its partitions are bounded by the configuration.
/// </remarks>
public sealed class NotificationBudget : IDisposable
{
    private readonly PartitionedRateLimiter<string> _windows;

    public NotificationBudget(IOptions<NotificationIngressOptions> options)
    {
        NotificationIngressOptions budget = options.Value;
        _windows = PartitionedRateLimiter.Create<string, string>(channel =>
            RateLimitPartition.GetFixedWindowLimiter(
                channel,
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = budget.PermitLimit,
                    Window = TimeSpan.FromSeconds(budget.WindowSeconds),
                    QueueLimit = 0
                }));
    }

    /// <summary>Spends one of the channel's permits, answering whether one was left in its window.</summary>
    public bool TryTake(string channel)
    {
        using RateLimitLease lease = _windows.AttemptAcquire(channel);
        return lease.IsAcquired;
    }

    public void Dispose() => _windows.Dispose();
}
