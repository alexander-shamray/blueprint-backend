namespace Common.Contracts.Inventory.V1;

/// <summary>A postcondition, not an undo: it always publishes <c>StockReleased</c> (ADR-024).</summary>
public sealed record ReleaseStock(Guid OrderId);
