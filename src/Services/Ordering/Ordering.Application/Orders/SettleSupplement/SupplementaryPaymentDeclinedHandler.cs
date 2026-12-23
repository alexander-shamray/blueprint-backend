using Common.Application;
using Common.Contracts.Payments.V1;

namespace Ordering.Application.Orders.SettleSupplement;

/// <summary>§3.2's subscription: the supplement will not be paid, so its proposal closes (ADR-374).</summary>
public sealed class SupplementaryPaymentDeclinedHandler(IDispatcher dispatcher)
    : IIntegrationEventHandler<SupplementaryPaymentDeclined>
{
    // The Result is dropped, as CommandConsumer drops one (§9.8): an order this service lacks is no retry's to find.
    public async Task HandleAsync(SupplementaryPaymentDeclined integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new SettleSupplementCommand(integrationEvent.OrderId, integrationEvent.Sequence, Paid: false),
            ct);
}
