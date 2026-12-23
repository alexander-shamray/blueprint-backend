using Common.Application;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales.RecordShipmentDelivered;

public sealed record RecordShipmentDeliveredCommand(OrderId Order, DateTimeOffset DeliveredAt) : ICommand<Result>;
