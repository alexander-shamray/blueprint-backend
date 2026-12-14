namespace Ordering.Infrastructure.Carts;

/// <summary>How long Ordering keeps a cart its customer has left.</summary>
public sealed class CartOptions
{
    public const string SectionName = "Ordering:Cart";

    /// <summary>Counted from the cart's last change, never from a read of it (ADR-349).</summary>
    public TimeSpan AbandonedAfter { get; set; } = TimeSpan.FromDays(30);
}
