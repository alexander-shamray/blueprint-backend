namespace Common.Infrastructure.Processes;

/// <summary>What <see cref="ProcessMetrics"/> asks of one process a service keeps instances of (ADR-277).</summary>
public interface IProcessStats
{
    /// <summary>The name <c>ProcessState.Process</c> answers with.</summary>
    string Process { get; }

    /// <summary>Every state an instance can rest in, and how long one may before it is stuck.</summary>
    /// <remarks>A state left out is watched by nothing, so each service holds this to its own states (§13.6).</remarks>
    IReadOnlyDictionary<string, TimeSpan> Limits { get; }

    /// <summary>Seconds the longest-waiting instance has been in <paramref name="state"/>; zero when none is.</summary>
    double OldestAgeSeconds(string state);
}
