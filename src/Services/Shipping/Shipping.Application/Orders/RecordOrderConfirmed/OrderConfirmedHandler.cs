using Common.Application;
using Common.Contracts.Ordering.V2;

namespace Shipping.Application.Orders.RecordOrderConfirmed;

/// <summary>Creates nothing: the shipment waits on <see cref="OrderPackedHandler"/> (ADR-314).</summary>
/// <remarks>Kept for its binding (ADR-026): <c>IntegrationEventConsumer</c> faults on no handler.</remarks>
public sealed class OrderConfirmedHandler : IIntegrationEventHandler<OrderConfirmed>
{
    public Task HandleAsync(OrderConfirmed integrationEvent, CancellationToken ct) => Task.CompletedTask;
}
