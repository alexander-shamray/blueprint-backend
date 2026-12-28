using Common.Application;
using Common.Contracts.Ordering.V2;

namespace Payments.Application.Orders.RecordOrderRepriced;

/// <summary>§3.2's subscription: a new attempt's amounts, which the command is held to (ADR-028).</summary>
public sealed class OrderRepricedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<OrderRepriced>
{
    public async Task HandleAsync(OrderRepriced integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new RecordOrderRepricedCommand(
                integrationEvent.OrderId,
                integrationEvent.Attempt,
                integrationEvent.TotalAmount,
                integrationEvent.AuthorisationAmount,
                integrationEvent.Currency),
            ct);
}
