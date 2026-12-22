using Common.Application;
using Receipts.Domain.Orders;

namespace Receipts.Application.Orders.RecordPaymentRefunded;

public sealed record RecordPaymentRefundedCommand(
    Guid OrderId,
    Guid RefundId,
    string Reference,
    decimal Amount,
    string Currency,
    DateTimeOffset RefundedAt,
    string? Channel = null,
    IReadOnlyList<RefundLine>? Lines = null) : ICommand<Result>;
