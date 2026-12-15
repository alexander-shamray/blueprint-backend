namespace Ordering.Application.RegularPurchases;

/// <summary>What counts as a regular purchase, and for how long one is remembered (ADR-353).</summary>
public sealed class RegularPurchaseOptions
{
    public const string SectionName = "Ordering:RegularPurchases";

    /// <summary>How far back orders are read, and how long after its last purchase a product is kept.</summary>
    public TimeSpan Window { get; set; } = TimeSpan.FromDays(365);

    /// <summary>On how many days within <see cref="Window"/> a product is bought before it is a regular one.</summary>
    public int MinPurchaseDays { get; set; } = 3;

    /// <summary>How long before its estimate a product is said to be running out.</summary>
    public TimeSpan RunningOutAhead { get; set; } = TimeSpan.FromDays(3);
}
