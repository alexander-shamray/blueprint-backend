namespace Common.Infrastructure.Switching;

/// <summary>A request for a pass before the next tick, which a worker may hand its loop (ADR-228).</summary>
public interface IPassWake
{
    /// <summary>Completes once a pass has been asked for, and stays complete until <see cref="Take"/>.</summary>
    Task Raised { get; }

    /// <summary>Clears the request, as the pass about to run answers every one made before it.</summary>
    void Take();
}
