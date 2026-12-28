using Common.Application;
using Common.Contracts.Ordering.V2;
using Notifications.Application.Rendering;

namespace Notifications.Application.Intake;

/// <summary>§3.2's subscription; the customer is told that a lower price was applied (ADR-418).</summary>
public sealed class OrderRepricedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<OrderRepriced>
{
    public async Task HandleAsync(OrderRepriced integrationEvent, CancellationToken ct)
    {
        // A proposal's id says the customer agreed to this price, and a publisher that names no previous total leaves
        // nothing to call lower.
        if (integrationEvent.ProposalId is not null ||
            integrationEvent.PreviousTotalAmount is not decimal previous ||
            integrationEvent.TotalAmount >= previous)
        {
            return;
        }

        await dispatcher.SendAsync(
            new RecordNotificationCommand(
                integrationEvent.MessageId,
                integrationEvent.CorrelationId,
                TemplateKeys.OrderPriceLowered,
                new NotificationParameters
                {
                    OrderId = integrationEvent.OrderId,
                    OccurredAt = integrationEvent.OccurredAt,
                    PreviousAmount = previous,
                    Amount = integrationEvent.TotalAmount,
                    Currency = integrationEvent.Currency
                },
                Order: null),
            ct);
    }
}
