using Common.Application;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales.RecordOrderPacked;

/// <summary>Keeps what was packed; its documents are the worker's, which may ask Inventory (ADR-370).</summary>
public sealed class RecordOrderPackedHandler(ISaleOrderRepository orders)
    : ICommandHandler<RecordOrderPackedCommand, Result>
{
    public async Task<Result> HandleAsync(RecordOrderPackedCommand command, CancellationToken ct)
    {
        SaleOrder order = await orders.GetOrAddForUpdateAsync(command.Order, ct);
        order.Pack(command.Sale);

        return Result.Success();
    }
}
