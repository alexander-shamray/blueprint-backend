namespace Common.Application;

/// <summary>An instance of a process that outlives a request, in the shape every service answers (ADR-277).</summary>
/// <param name="Process">The process's name, which its <c>business.process.overdue</c> series carries too.</param>
/// <param name="Since">When it entered <paramref name="State"/>; null is unknown, never the instance's start.</param>
/// <param name="WaitsFor">Every answer it is still owed, as codes of the owning service.</param>
public record ProcessState(
    string Process,
    Guid Id,
    string State,
    DateTimeOffset? Since,
    IReadOnlyList<string> WaitsFor);
