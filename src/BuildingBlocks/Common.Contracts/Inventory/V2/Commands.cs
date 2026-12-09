namespace Common.Contracts.Inventory.V2;

/// <summary>Sent by the saga to <c>inventory-commands</c> (§9.6), for an order placed in version 2 (ADR-281).</summary>
public sealed record ReserveStock(Guid OrderId, IReadOnlyList<StockLine> Lines);

/// <summary>No unit: Inventory counts what it is told to, and Ordering will judge the quantity (ADR-268).</summary>
public sealed record StockLine(Guid ProductId, decimal Quantity);
