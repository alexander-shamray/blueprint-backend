using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Common.Infrastructure.Switching;

/// <summary>Reports Degraded while any name is switched off or the switches cannot be read (ADR-115).</summary>
/// <remarks>Degraded answers 200 on <c>/health/ready</c> (§13.5), so the pod stays in service.</remarks>
public sealed class OperatorSwitchHealthCheck(OperatorSwitches switches) : IHealthCheck
{
    public const string Name = "operator-switches";

    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyCollection<string> off = switches.Off;
        string? named = off.Count == 0 ? null : $"Switched off by an operator: {string.Join(", ", off)}.";

        // Whether or not a name is off: a scalar reloaded in binds as nothing off, which would read as healthy.
        string?[] reasons = [switches.Unreadable, named];
        string description = string.Join(" ", reasons.OfType<string>());

        return Task.FromResult(
            description.Length == 0 ? HealthCheckResult.Healthy() : HealthCheckResult.Degraded(description));
    }
}
