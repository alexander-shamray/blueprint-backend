using Common.Application;
using Common.Contracts.Ordering.V2;

namespace Shipping.Application.Orders.RecordOrderConfirmed;

/// <summary>§3.2's subscription the shipment waits on once the order's content is final (ADR-314).</summary>
/// <remarks>The same creation as <see cref="OrderConfirmedHandler"/>'s, which finds the shipment either made.</remarks>
public sealed class OrderPackedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<OrderPacked>
{
    public async Task HandleAsync(OrderPacked integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new CreateShipmentCommand(integrationEvent.OrderId, integrationEvent.ErasedUnder),
            ct);
}
