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

        Task supplements = EndSupplementsAsync(first, recorded.Value, ct);
        await supplements.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        try
        {
            // The refunds the units above saved, and any an earlier message saved and did not ask for (ADR-406).
            await SavedRefunds.AskAsync(dispatcher, integrationEvent.OrderId, ct);
        }
        finally
        {
            // A supplement that cannot be ended keeps no refund waiting, and its fault is the one a retry goes by.
            await supplements;
        }
    }

    private async Task EndSupplementsAsync(
        RecordOrderCancelledCommand first,
        IReadOnlyList<int> sequences,
        CancellationToken ct)
    {
        foreach (int sequence in sequences)
            await dispatcher.SendAsync(first with { Sequence = sequence }, ct);
    }
}
