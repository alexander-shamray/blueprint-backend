using Common.Application;
using Common.Contracts.Ordering.V2;
using Notifications.Application.Rendering;

namespace Notifications.Application.Intake;

/// <summary>§3.2's subscription; the customer is told that an amendment waits for their answer (ADR-336).</summary>
public sealed class OrderAmendmentProposedHandler(IDispatcher dispatcher)
    : IIntegrationEventHandler<OrderAmendmentProposed>
{
    public async Task HandleAsync(OrderAmendmentProposed integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new RecordNotificationCommand(
                integrationEvent.MessageId,
                integrationEvent.CorrelationId,
                TemplateKeys.OrderAmendmentProposed,
                new NotificationParameters
                {
                    OrderId = integrationEvent.OrderId,
                    OccurredAt = integrationEvent.OccurredAt,
                    Amount = integrationEvent.TotalAmount,
                    Currency = integrationEvent.Currency
                },
                Order: null),
            ct);
}
