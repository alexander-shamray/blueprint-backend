using Common.Application;

namespace Ordering.Application.Orders.ConfirmStock;

/// <summary>Record that Inventory has held stock, from <c>StockReservedHandler</c>; not a contract (§3.2).</summary>
/// <remarks>Dispatched, so the work runs in §6.3's pipeline, where its domain event is staged (§7.5).</remarks>
/// <param name="HeldAt">The location holding each product, or null where the event did not say (ADR-358).</param>
public sealed record ConfirmStockCommand(Guid OrderId, IReadOnlyDictionary<Guid, Guid>? HeldAt = null)
    : ICommand<Result>;
