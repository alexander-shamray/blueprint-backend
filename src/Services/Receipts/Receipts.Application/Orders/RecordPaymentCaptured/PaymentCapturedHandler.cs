using Common.Application;
using Common.Contracts.Payments.V1;

namespace Receipts.Application.Orders.RecordPaymentCaptured;

/// <summary>§3.2's subscription: money taken, which a sale receipt waits for beside the packing.</summary>
public sealed class PaymentCapturedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<PaymentCaptured>
{
    public async Task HandleAsync(PaymentCaptured integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new RecordPaymentCapturedCommand(
                integrationEvent.OrderId,
                integrationEvent.Reference,
                integrationEvent.Amount,
                integrationEvent.Currency,
                integrationEvent.OccurredAt,
                integrationEvent.Channel,
                integrationEvent.Returning ?? 0m,
                integrationEvent.Sequence ?? 0),
            ct);
}
