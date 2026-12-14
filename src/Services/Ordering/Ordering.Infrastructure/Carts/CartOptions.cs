namespace Ordering.Infrastructure.Carts;

/// <summary>How long Ordering keeps a cart nobody has come back to.</summary>
public sealed class CartOptions
{
    public const string SectionName = "Ordering:Cart";

    /// <summary>For a customer's, counted from the cart's last change, never from a read of it (ADR-349).</summary>
    public TimeSpan AbandonedAfter { get; set; } = TimeSpan.FromDays(30);

    /// <summary>The same for a visitor's, which is lost once the browser forgets its token (ADR-350).</summary>
    public TimeSpan VisitorAbandonedAfter { get; set; } = TimeSpan.FromDays(7);
}
