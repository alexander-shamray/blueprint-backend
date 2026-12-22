using Common.Application;
using Receipts.Domain.Orders;

namespace Receipts.Application.Orders.RecordPaymentRefunded;

/// <summary>Keeps a refund, and the receipt it makes due: the sale's, or one of its own (ADR-354).</summary>
public sealed class RecordPaymentRefundedHandler(IOrderRecordRepository orders, TimeProvider clock)
    : ICommandHandler<RecordPaymentRefundedCommand, Result>
{
    public async Task<Result> HandleAsync(RecordPaymentRefundedCommand command, CancellationToken ct)
    {
        OrderRecord order = await orders.GetOrAddForUpdateAsync(new OrderId(command.OrderId), ct);

        // Read under the lock, so it cannot precede the instant of a writer this one waited behind.
        DateTimeOffset now = clock.GetUtcNow();

        orders.AddReceipts(order.Return(
            new Refund(
                command.RefundId,
                command.Reference,
                command.Amount,
                command.Currency,
                command.RefundedAt,
                command.Channel,
                command.Lines),
            now));
        return Result.Success();
    }
}
