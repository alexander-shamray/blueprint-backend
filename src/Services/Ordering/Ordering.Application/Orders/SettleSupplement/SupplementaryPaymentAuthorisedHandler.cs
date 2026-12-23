using Common.Application;
using Common.Contracts.Payments.V1;

namespace Ordering.Application.Orders.SettleSupplement;

/// <summary>§3.2's subscription: the supplement is paid, so its amendment is applied (ADR-374).</summary>
public sealed class SupplementaryPaymentAuthorisedHandler(IDispatcher dispatcher)
    : IIntegrationEventHandler<SupplementaryPaymentAuthorised>
{
    // The Result is dropped, as CommandConsumer drops one (§9.8): an order this service lacks is no retry's to find.
    public async Task HandleAsync(SupplementaryPaymentAuthorised integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new SettleSupplementCommand(integrationEvent.OrderId, integrationEvent.Sequence, Paid: true),
            ct);
}
