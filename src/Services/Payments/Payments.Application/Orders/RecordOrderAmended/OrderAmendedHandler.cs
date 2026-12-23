using Common.Application;
using Common.Contracts.Ordering.V2;
using Payments.Application.Intents.CapturePayment;

namespace Payments.Application.Orders.RecordOrderAmended;

/// <summary>§3.2's subscription: an amended order's total replaces the one placed, which despatch captures.</summary>
public sealed class OrderAmendedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<OrderAmended>
{
    public async Task HandleAsync(OrderAmended integrationEvent, CancellationToken ct)
    {
        RecordOrderAmendedCommand amended = new(
            integrationEvent.OrderId,
            integrationEvent.Revision,
            integrationEvent.TotalAmount,
            integrationEvent.Currency,
            integrationEvent.SupplementSequence);

        // Each answer names an older payment than the last, so the loop ends with the order's first.
        AmendedReturn? next = (await dispatcher.SendAsync(amended, ct)).Value;
        while (next is not null)
            next = (await dispatcher.SendAsync(amended with { Next = next }, ct)).Value;

        // Takes what a despatch already recorded left, the supplement being no part of the order then (ADR-373).
        if (integrationEvent.SupplementSequence is not null)
        {
            await dispatcher.SendAsync(
                new CapturePaymentCommand(integrationEvent.OrderId, null, null, AfterDespatch: true),
                ct);
        }
    }
}
