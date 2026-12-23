using Common.Application;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales.RecordShipmentDelivered;

public sealed class RecordShipmentDeliveredHandler(ISaleOrderRepository orders)
    : ICommandHandler<RecordShipmentDeliveredCommand, Result>
{
    public async Task<Result> HandleAsync(RecordShipmentDeliveredCommand command, CancellationToken ct)
    {
        SaleOrder order = await orders.GetOrAddForUpdateAsync(command.Order, ct);
        order.Deliver(command.DeliveredAt);

        return Result.Success();
    }
}
