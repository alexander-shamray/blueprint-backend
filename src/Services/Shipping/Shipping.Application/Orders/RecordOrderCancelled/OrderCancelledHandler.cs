using Common.Application;
using Common.Contracts.Ordering.V1;

namespace Shipping.Application.Orders.RecordOrderCancelled;

/// <summary>Voids a shipment no pass has taken, or records the request, which a worker takes to the carrier.</summary>
public sealed class OrderCancelledHandler(IDispatcher dispatcher) : IIntegrationEventHandler<OrderCancelled>
{
    public async Task HandleAsync(OrderCancelled integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(new VoidShipmentCommand(integrationEvent.OrderId), ct);
}
