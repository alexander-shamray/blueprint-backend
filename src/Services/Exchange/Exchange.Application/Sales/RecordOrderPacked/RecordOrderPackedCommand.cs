using Common.Application;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales.RecordOrderPacked;

public sealed record RecordOrderPackedCommand(OrderId Order, PackedSale Sale) : ICommand<Result>;
