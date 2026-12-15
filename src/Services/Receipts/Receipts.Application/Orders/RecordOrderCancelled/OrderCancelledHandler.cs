using Common.Application;
using Common.Contracts.Ordering.V1;

namespace Receipts.Application.Orders.RecordOrderCancelled;

/// <summary>§3.2's subscription: money collected for a cancelled order is no sale (ADR-271).</summary>
public sealed class OrderCancelledHandler(IDispatcher dispatcher) : IIntegrationEventHandler<OrderCancelled>
{
    public async Task HandleAsync(OrderCancelled integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new RecordOrderCancelledCommand(integrationEvent.OrderId, integrationEvent.OccurredAt),
            ct);
}
