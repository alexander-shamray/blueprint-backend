using Common.Application;
using Common.Contracts.Ordering.V1;
using Exchange.Application.Flows;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales.RecordOrderCancelled;

/// <summary>§3.2's subscription: a cancelled order's sale is not told, or is taken back.</summary>
public sealed class OrderCancelledHandler(IDispatcher dispatcher, ExchangeSwitch exchange)
    : IIntegrationEventHandler<OrderCancelled>
{
    public async Task HandleAsync(OrderCancelled integrationEvent, CancellationToken ct)
    {
        if (exchange.On)
        {
            await dispatcher.SendAsync(
                new RecordOrderCancelledCommand(
                    new OrderId(integrationEvent.OrderId),
                    integrationEvent.OccurredAt),
                ct);
        }
    }
}
