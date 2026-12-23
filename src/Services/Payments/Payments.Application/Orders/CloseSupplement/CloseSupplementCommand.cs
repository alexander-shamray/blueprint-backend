using Common.Application;

namespace Payments.Application.Orders.CloseSupplement;

public sealed record CloseSupplementCommand(Guid OrderId, int Sequence, DateTimeOffset ClosedAt) : ICommand<Result>;
