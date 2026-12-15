using Common.Application;

namespace Receipts.Application.Orders.RecordPaymentRefunded;

public sealed record RecordPaymentRefundedCommand(
    Guid OrderId,
    Guid RefundId,
    string Reference,
    decimal Amount,
    string Currency,
    DateTimeOffset RefundedAt) : ICommand<Result>;
