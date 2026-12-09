using Common.Application;
using Common.Contracts;
using Common.Contracts.Ordering.V1;
using Notifications.Application.Rendering;
using V2 = Common.Contracts.Ordering.V2;

namespace Notifications.Application.Intake;

/// <summary>§3.2's subscription; the order record it may create names the customer four events wait on.</summary>
public sealed class OrderPlacedHandler(ErasedIntake intake)
    : IIntegrationEventHandler<OrderPlaced>,
      IIntegrationEventHandler<V2.OrderPlaced>
{
    public Task HandleAsync(OrderPlaced integrationEvent, CancellationToken ct) =>
        RecordAsync(
            integrationEvent,
            integrationEvent.OrderId,
            integrationEvent.CustomerId,
            integrationEvent.TotalAmount,
            integrationEvent.Currency,
            integrationEvent.ErasedUnder,
            ct);

    public Task HandleAsync(V2.OrderPlaced integrationEvent, CancellationToken ct) =>
        RecordAsync(
            integrationEvent,
            integrationEvent.OrderId,
            integrationEvent.CustomerId,
            integrationEvent.TotalAmount,
            integrationEvent.Currency,
            integrationEvent.ErasedUnder,
            ct);

    private async Task RecordAsync(
        IIntegrationEvent envelope,
        Guid orderId,
        Guid customerId,
        decimal totalAmount,
        string currency,
        IReadOnlyList<Guid>? erasedUnder,
        CancellationToken ct) =>
        await intake.RecordAsync(
            new RecordNotificationCommand(
                envelope.MessageId,
                envelope.CorrelationId,
                TemplateKeys.OrderPlaced,
                new NotificationParameters
                {
                    OrderId = orderId,
                    OccurredAt = envelope.OccurredAt,
                    Amount = totalAmount,
                    Currency = currency
                },
                new OrderFact(customerId, Cancellation: null, erasedUnder)),
            ct);
}
