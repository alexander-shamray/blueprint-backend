namespace Ordering.Domain.Orders;

/// <summary>A batch goods were taken from and how much of it, in the line's unit (ADR-359).</summary>
/// <param name="Code">As it was scanned; only Inventory and the system behind it know which batch it is.</param>
public sealed record LineBatch(string Code, decimal Quantity)
{
    /// <summary>What Inventory's own batch code holds, so no code a page can import is refused here.</summary>
    public const int MaxCodeLength = 64;
}
