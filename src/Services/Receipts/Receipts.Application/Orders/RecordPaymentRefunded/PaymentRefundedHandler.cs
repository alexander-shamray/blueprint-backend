using Common.Application;
using Common.Contracts.Payments.V1;
using Receipts.Domain.Orders;

namespace Receipts.Application.Orders.RecordPaymentRefunded;

/// <summary>§3.2's subscription: money returned, off the sale before its receipt is due and on its own after.</summary>
/// <remarks>ADR-258: a message of the version before has no refund id, and its order's stands in for one.</remarks>
public sealed class PaymentRefundedHandler(IDispatcher dispatcher) : IIntegrationEventHandler<PaymentRefunded>
{
    public async Task HandleAsync(PaymentRefunded integrationEvent, CancellationToken ct) =>
        await dispatcher.SendAsync(
            new RecordPaymentRefundedCommand(
                integrationEvent.OrderId,
                integrationEvent.RefundId ?? integrationEvent.OrderId,
                integrationEvent.Reference,
                integrationEvent.Amount,
                integrationEvent.Currency,
                integrationEvent.OccurredAt,
                integrationEvent.Channel,
                integrationEvent.Lines?.Select(l => new RefundLine(l.LineId, l.Quantity, l.Amount)).ToArray()),
            ct);
}
