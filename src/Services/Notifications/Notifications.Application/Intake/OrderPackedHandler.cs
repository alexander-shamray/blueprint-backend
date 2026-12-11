using Common.Application;
using Common.Contracts.Ordering.V2;
using Notifications.Application.Rendering;

namespace Notifications.Application.Intake;

/// <summary>§3.2's subscription; an order never amended owes nothing, as confirmed with its total (ADR-327).</summary>
public sealed class OrderPackedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<OrderPacked>
{
    public async Task HandleAsync(OrderPacked integrationEvent, CancellationToken ct)
    {
        if (integrationEvent.Revision <= 0)
            return;

        await dispatcher.SendAsync(
            new RecordNotificationCommand(
                integrationEvent.MessageId,
                integrationEvent.CorrelationId,
                TemplateKeys.OrderPacked,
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
}
