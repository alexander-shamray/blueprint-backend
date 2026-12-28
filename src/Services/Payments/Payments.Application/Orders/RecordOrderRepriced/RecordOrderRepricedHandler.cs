using Common.Application;
using Payments.Domain.Orders;

namespace Payments.Application.Orders.RecordOrderRepriced;

public sealed class RecordOrderRepricedHandler(IPaymentOrderStore orders)
    : ICommandHandler<RecordOrderRepricedCommand, Result>
{
    public async Task<Result> HandleAsync(RecordOrderRepricedCommand command, CancellationToken ct)
    {
        OrderId order = new(command.OrderId);

        // The order's lock, which every writer of the record holds (ADR-049).
        await orders.LockAsync(order, ct);
        await orders.RecordRepricedAsync(
            order,
            command.Attempt,
            command.TotalAmount,
            command.AuthorisationAmount,
            command.Currency,
            ct);

        return Result.Success();
    }
}
