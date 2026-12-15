using Common.Application;
using Receipts.Domain.Orders;

namespace Receipts.Application.Orders.RecordOrderPacked;

public sealed record RecordOrderPackedCommand(Guid OrderId, PackedContent Content, DateTimeOffset PackedAt)
    : ICommand<Result>;
