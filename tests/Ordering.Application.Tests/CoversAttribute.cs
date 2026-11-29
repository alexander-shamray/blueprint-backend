namespace Ordering.Application.Tests;

/// <summary>The saga transition a test drives: an event in a state, named as the machine names them
/// (§9.6).</summary>
/// <remarks>Here, not beside the journeys, so §12.5's suite can carry it too; §12.1's coverage test reads
/// both.</remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class CoversAttribute(string state, string @event) : Attribute
{
    public string State { get; } = state;

    public string Event { get; } = @event;
}
