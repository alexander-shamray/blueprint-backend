using Common.Application;
using Common.Contracts.Receipts.V1;
using Notifications.Application.Rendering;

namespace Notifications.Application.Intake;

/// <summary>§3.2's subscription; it names an order and no customer, so the row waits on the order record.</summary>
/// <remarks>A notice for each receipt, and none of what verifies one: the customer reads that from Receipts
/// (ADR-366).</remarks>
public sealed class ReceiptIssuedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<ReceiptIssued>
{
    public async Task HandleAsync(ReceiptIssued integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new RecordNotificationCommand(
                integrationEvent.MessageId,
                integrationEvent.CorrelationId,
                TemplateKeys.ReceiptIssued,
                new NotificationParameters
                {
                    OrderId = integrationEvent.OrderId,
                    OccurredAt = integrationEvent.OccurredAt
                },
                Order: null),
            ct);
}
