using Common.Application;
using Receipts.Domain.Orders;

namespace Receipts.Application.Orders.RecordPaymentCaptured;

/// <summary>Keeps a capture, and the sale receipt it makes due where the order is already packed (ADR-354).</summary>
public sealed class RecordPaymentCapturedHandler(IOrderRecordRepository orders, TimeProvider clock)
    : ICommandHandler<RecordPaymentCapturedCommand, Result>
{
    public async Task<Result> HandleAsync(RecordPaymentCapturedCommand command, CancellationToken ct)
    {
        OrderRecord order = await orders.GetOrAddForUpdateAsync(new OrderId(command.OrderId), ct);

        // Read under the lock, so it cannot precede the instant of a writer this one waited behind.
        DateTimeOffset now = clock.GetUtcNow();

        orders.AddReceipts(order.Take(
            new Capture(
                command.Reference,
                command.Amount,
                command.Currency,
                command.CapturedAt,
                command.Channel,
                command.Returning,
                command.Sequence),
            now));
        return Result.Success();
    }
}
