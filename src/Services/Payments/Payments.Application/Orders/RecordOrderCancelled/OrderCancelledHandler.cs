using Common.Application;
using Common.Contracts.Ordering.V1;
using Payments.Application.Refunds;

namespace Payments.Application.Orders.RecordOrderCancelled;

/// <summary>Records the cancellation, which voids an authorisation (§9.6) and refuses a later one (ADR-049).</summary>
public sealed class OrderCancelledHandler(IDispatcher dispatcher) : IIntegrationEventHandler<OrderCancelled>
{
    // Every unit is a repeat's to run again, so a fault between two is finished by the redelivery.
    public async Task HandleAsync(OrderCancelled integrationEvent, CancellationToken ct)
    {
        RecordOrderCancelledCommand first = new(integrationEvent.OrderId, integrationEvent.OccurredAt);
        Result<IReadOnlyList<int>> recorded = await dispatcher.SendAsync(first, ct);

        foreach (int sequence in recorded.Value)
            await dispatcher.SendAsync(first with { Sequence = sequence }, ct);

        // The cancellation returned the rest, so a refund saved before it still has to be asked for (ADR-406).
        await SavedRefunds.AskAsync(dispatcher, integrationEvent.OrderId, ct);
    }
}
