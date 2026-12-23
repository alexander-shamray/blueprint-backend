using Common.Application;
using Common.Contracts.Ordering.V2;

namespace Payments.Application.Orders.CloseSupplement;

/// <summary>§3.2's subscription: a proposal that closed unapplied no longer wants its supplement (ADR-372).</summary>
public sealed class OrderAmendmentClosedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<OrderAmendmentClosed>
{
    public async Task HandleAsync(OrderAmendmentClosed integrationEvent, CancellationToken ct)
    {
        // Absent where the proposal was never accepted with one, whose payment there is none of.
        if (integrationEvent.SupplementSequence is not { } sequence)
            return;

        await dispatcher.SendAsync(
            new CloseSupplementCommand(integrationEvent.OrderId, sequence, integrationEvent.OccurredAt),
            ct);
    }
}
