using Common.Application;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales.RecordOrderCancelled;

public sealed record RecordOrderCancelledCommand(OrderId Order, DateTimeOffset CancelledAt) : ICommand<Result>;
