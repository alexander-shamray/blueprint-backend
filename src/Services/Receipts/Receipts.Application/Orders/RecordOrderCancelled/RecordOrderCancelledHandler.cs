using Common.Application;
using Receipts.Domain.Orders;

namespace Receipts.Application.Orders.RecordOrderCancelled;

/// <summary>Keeps that an order was cancelled, so no sale receipt comes due after it (ADR-354).</summary>
public sealed class RecordOrderCancelledHandler(IOrderRecordRepository orders, TimeProvider clock)
    : ICommandHandler<RecordOrderCancelledCommand, Result>
{
    public async Task<Result> HandleAsync(RecordOrderCancelledCommand command, CancellationToken ct)
    {
        OrderRecord order = await orders.GetOrAddForUpdateAsync(new OrderId(command.OrderId), ct);
        order.Cancel(command.CancelledAt, clock.GetUtcNow());
        return Result.Success();
    }
}
