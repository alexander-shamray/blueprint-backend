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
        IReadOnlyCollection<string> named = switches.Off;
        IReadOnlyCollection<string> declared = named.Count == 0 ? [] : switches.Declared;

        // A name nothing declares is never said to be off: the part the operator meant is still working.
        string[] off = [.. named.Where(declared.Contains)];
        string[] unknown = [.. named.Where(name => !declared.Contains(name)).Select(name => $"'{name}'")];
        string? switched = off.Length == 0 ? null : $"Switched off by an operator: {string.Join(", ", off)}.";
        string? mistaken = unknown.Length == 0
            ? null
            : $"No receive endpoint or worker declares {string.Join(", ", unknown)}, which switches nothing off.";

        // Whether or not a name is off: a scalar reloaded in binds as nothing off, which would read as healthy.
        string?[] reasons = [switches.Unreadable, switched, mistaken];
        string description = string.Join(" ", reasons.OfType<string>());

        return Task.FromResult(
            description.Length == 0 ? HealthCheckResult.Healthy() : HealthCheckResult.Degraded(description));
    }
}
