using Common.Application;

namespace Payments.Application.Orders.RecordSupplement;

public sealed record RecordSupplementCommand(Guid OrderId, int Sequence, decimal Amount, string Currency)
    : ICommand<Result>;
