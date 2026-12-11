using Common.Application;
using Common.Contracts.Ordering.V2;

namespace Payments.Application.Orders.RecordOrderAmended;

/// <summary>§3.2's subscription: an amended order's total replaces the one placed, which despatch captures.</summary>
public sealed class OrderAmendedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<OrderAmended>
{
    public async Task HandleAsync(OrderAmended integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new RecordOrderAmendedCommand(
                integrationEvent.OrderId,
                integrationEvent.Revision,
                integrationEvent.TotalAmount,
                integrationEvent.Currency),
            ct);
}
