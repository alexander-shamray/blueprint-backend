using Common.Application;
using Common.Contracts.Shipping.V1;
using Exchange.Application.Flows;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales.RecordShipmentDelivered;

/// <summary>§3.2's subscription: a delivery is a status of the order's documents.</summary>
public sealed class ShipmentDeliveredHandler(IDispatcher dispatcher, ExchangeSwitch exchange)
    : IIntegrationEventHandler<ShipmentDelivered>
{
    public async Task HandleAsync(ShipmentDelivered integrationEvent, CancellationToken ct)
    {
        if (exchange.On)
        {
            await dispatcher.SendAsync(
                new RecordShipmentDeliveredCommand(
                    new OrderId(integrationEvent.OrderId),
                    integrationEvent.OccurredAt),
                ct);
        }
    }
}
