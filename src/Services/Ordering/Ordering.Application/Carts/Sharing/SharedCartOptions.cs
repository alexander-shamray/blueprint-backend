namespace Ordering.Application.Carts.Sharing;

/// <summary>How long an exchange of a cart may take (ADR-355).</summary>
public sealed class SharedCartOptions
{
    public const string SectionName = "Ordering:SharedCart";

    /// <summary>How long a link is good for, how long after that it is still said to have expired, and how long a
    /// returned copy waits for its sender.</summary>
    public TimeSpan Window { get; set; } = TimeSpan.FromDays(14);
}
