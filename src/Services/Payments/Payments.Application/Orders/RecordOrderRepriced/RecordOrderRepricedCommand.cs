using Common.Application;

namespace Payments.Application.Orders.RecordOrderRepriced;

public sealed record RecordOrderRepricedCommand(
    Guid OrderId,
    int Attempt,
    decimal TotalAmount,
    decimal AuthorisationAmount,
    string Currency) : ICommand<Result>;
