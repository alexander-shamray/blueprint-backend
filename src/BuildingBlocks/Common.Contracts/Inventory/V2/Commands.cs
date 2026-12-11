namespace Common.Contracts.Inventory.V2;

/// <summary>Sent by the saga to <c>inventory-commands</c> (§9.6), with a decimal quantity (ADR-282).</summary>
public sealed record ReserveStock(Guid OrderId, IReadOnlyList<StockLine> Lines);

/// <summary>No unit: Inventory counts what it is told to, and Ordering will judge the quantity (ADR-268).</summary>
public sealed record StockLine(Guid ProductId, decimal Quantity)
{
    /// <summary>Where the line must be held; absent, it takes the default allocation (ADR-328).</summary>
    public Guid? LocationId { get; init; }
}
