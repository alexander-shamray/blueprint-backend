using Common.Application;

namespace Receipts.Application.Orders.RecordOrderCancelled;

public sealed record RecordOrderCancelledCommand(Guid OrderId, DateTimeOffset CancelledAt) : ICommand<Result>;
