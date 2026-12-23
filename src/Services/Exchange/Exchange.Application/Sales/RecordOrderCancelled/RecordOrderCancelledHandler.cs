using Common.Application;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales.RecordOrderCancelled;

/// <summary>Kept for an order never heard of too, since nothing orders a cancellation after the packing (§9.4).
/// </summary>
public sealed class RecordOrderCancelledHandler(ISaleOrderRepository orders, TimeProvider clock)
    : ICommandHandler<RecordOrderCancelledCommand, Result>
{
    public async Task<Result> HandleAsync(RecordOrderCancelledCommand command, CancellationToken ct)
    {
        SaleOrder order = await orders.GetOrAddForUpdateAsync(command.Order, ct);
        order.Cancel(command.CancelledAt, clock.GetUtcNow());

        return Result.Success();
    }
}
