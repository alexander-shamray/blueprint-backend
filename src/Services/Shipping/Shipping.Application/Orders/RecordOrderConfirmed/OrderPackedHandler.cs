using Common.Application;
using Common.Contracts.Ordering.V2;

namespace Shipping.Application.Orders.RecordOrderConfirmed;

/// <summary>§3.2's subscription the shipment waits on once the order's content is final (ADR-314).</summary>
/// <remarks><c>OrderPacked</c> carries no address (ADR-035); the worker asks Ordering for one (ADR-052).</remarks>
public sealed class OrderPackedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<OrderPacked>
{
    public async Task HandleAsync(OrderPacked integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new CreateShipmentCommand(integrationEvent.OrderId, integrationEvent.ErasedUnder),
            ct);
}
