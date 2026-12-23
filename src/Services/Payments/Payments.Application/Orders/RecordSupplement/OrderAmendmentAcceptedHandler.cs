using Common.Application;
using Common.Contracts.Ordering.V2;

namespace Payments.Application.Orders.RecordSupplement;

/// <summary>§3.2's subscription: what a customer agreed to pay above what is held, which the command is held to
/// (ADR-028, ADR-372).</summary>
public sealed class OrderAmendmentAcceptedHandler(IDispatcher dispatcher)
    : IIntegrationEventHandler<OrderAmendmentAccepted>
{
    public async Task HandleAsync(OrderAmendmentAccepted integrationEvent, CancellationToken ct)
    {
        // Neither is stated where what is held covers the proposal: nothing more is paid.
        if (integrationEvent is not { SupplementSequence: { } sequence, SupplementAmount: { } amount })
            return;

        await dispatcher.SendAsync(
            new RecordSupplementCommand(integrationEvent.OrderId, sequence, amount, integrationEvent.Currency),
            ct);
    }
}
