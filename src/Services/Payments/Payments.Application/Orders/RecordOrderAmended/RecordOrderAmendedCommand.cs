using Common.Application;

namespace Payments.Application.Orders.RecordOrderAmended;

public sealed record RecordOrderAmendedCommand(Guid OrderId, int Revision, decimal TotalAmount, string Currency)
    : ICommand<Result>;
