using Common.Application;
using Receipts.Domain.Orders;

namespace Receipts.Application.Orders.RecordOrderPacked;

/// <summary>Keeps what was packed, and the sale receipt it makes due where the money is already in (ADR-354).</summary>
public sealed class RecordOrderPackedHandler(IOrderRecordRepository orders, TimeProvider clock)
    : ICommandHandler<RecordOrderPackedCommand, Result>
{
    public async Task<Result> HandleAsync(RecordOrderPackedCommand command, CancellationToken ct)
    {
        OrderRecord order = await orders.GetOrAddForUpdateAsync(new OrderId(command.OrderId), ct);

        // Read under the lock, so it cannot precede the instant of a writer this one waited behind.
        DateTimeOffset now = clock.GetUtcNow();

        orders.AddReceipts(order.Pack(
            command.Content,
            command.PackedAt,
            now,
            command.CustomerId,
            command.ErasedUnder,
            command.SupplementSequences));
        return Result.Success();
    }
}
