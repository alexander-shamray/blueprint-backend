using Common.Application;
using Common.Contracts;
using Common.Contracts.Ordering.V1;
using Notifications.Application.Rendering;
using V2 = Common.Contracts.Ordering.V2;

namespace Notifications.Application.Intake;

/// <summary>§3.2's subscription; it creates the order record only when it is Ordering's first to arrive.</summary>
public sealed class OrderConfirmedHandler(ErasedIntake intake)
    : IIntegrationEventHandler<OrderConfirmed>,
      IIntegrationEventHandler<V2.OrderConfirmed>
{
    public Task HandleAsync(OrderConfirmed integrationEvent, CancellationToken ct) =>
        RecordAsync(
            integrationEvent,
            integrationEvent.OrderId,
            integrationEvent.CustomerId,
            integrationEvent.TotalAmount,
            integrationEvent.Currency,
            integrationEvent.ErasedUnder,
            ct);

    public Task HandleAsync(V2.OrderConfirmed integrationEvent, CancellationToken ct) =>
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
                TemplateKeys.OrderConfirmed,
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
