using Common.Application;
using Common.Contracts.Ordering.V2;
using Payments.Application.Intents.CapturePayment;
using Payments.Application.Refunds;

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

        // Takes what a despatch already recorded left, the supplement being no part of the order then (ADR-373), and
        // asks for the saved refunds after it.
        if (integrationEvent.SupplementSequence is not null)
        {
            await dispatcher.SendAsync(
                new CapturePaymentCommand(integrationEvent.OrderId, null, null, AfterDespatch: true),
                ct);

            return;
        }

        // Whatever the revision came to: a refund an earlier delivery saved and got no answer for is finished here.
        await SavedRefunds.AskAsync(dispatcher, integrationEvent.OrderId, ct);
    }
}
