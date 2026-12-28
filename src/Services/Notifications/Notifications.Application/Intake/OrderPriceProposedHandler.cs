using Common.Application;
using Common.Contracts.Ordering.V2;
using Notifications.Application.Rendering;

namespace Notifications.Application.Intake;

/// <summary>§3.2's subscription; the customer is told of a new price and by when to answer (ADR-419).</summary>
public sealed class OrderPriceProposedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<OrderPriceProposed>
{
    public async Task HandleAsync(OrderPriceProposed integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new RecordNotificationCommand(
                integrationEvent.MessageId,
                integrationEvent.CorrelationId,
                TemplateKeys.OrderPriceProposed,
                new NotificationParameters
                {
                    OrderId = integrationEvent.OrderId,
                    OccurredAt = integrationEvent.OccurredAt,
                    PreviousAmount = integrationEvent.HeldTotalAmount,
                    Amount = integrationEvent.TotalAmount,
                    Currency = integrationEvent.Currency,
                    AnswerBy = integrationEvent.ExpiresAt
                },
                Order: null),
            ct);
}
