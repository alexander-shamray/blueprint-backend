using Common.Application;
using Common.Contracts.Ordering.V2;
using Notifications.Application.Rendering;

namespace Notifications.Application.Intake;

/// <summary>§3.2's subscription; a customer who asked for it is told that something is running out.</summary>
/// <remarks>The reminder's id stands where an order's does, so its record names the customer to the send and to an
/// erasure as an order's record would (ADR-364).</remarks>
public sealed class RegularPurchasesRunningOutHandler(ErasedIntake intake)
    : IIntegrationEventHandler<RegularPurchasesRunningOut>
{
    public async Task HandleAsync(RegularPurchasesRunningOut integrationEvent, CancellationToken ct) =>
        await intake.RecordAsync(
            new RecordNotificationCommand(
                integrationEvent.MessageId,
                integrationEvent.CorrelationId,
                TemplateKeys.RunningOut,
                new NotificationParameters
                {
                    OrderId = integrationEvent.ReminderId,
                    OccurredAt = integrationEvent.OccurredAt
                },
                new OrderFact(integrationEvent.CustomerId, Cancellation: null, integrationEvent.ErasedUnder)),
            ct);
}
