using Common.Application;
using Common.Contracts.Inventory.V1;

namespace Ordering.Application.Orders.ReturnMovedLines;

/// <summary>§3.2's subscription: a line Inventory could not move goes back to where it is held (ADR-381).</summary>
public sealed class StockMoveFailedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<StockMoveFailed>
{
    // The Result is dropped, as CommandConsumer drops one (§9.8): an order that has moved on is no retry's to change.
    public async Task HandleAsync(StockMoveFailed integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new ReturnMovedLinesCommand(
                integrationEvent.OrderId,
                integrationEvent.Revision,
                [
                    .. integrationEvent.Lines.Select(l =>
                        new ReturnedLine(l.ProductId, l.RequestedLocationId, l.LocationId))
                ]),
            ct);
}
