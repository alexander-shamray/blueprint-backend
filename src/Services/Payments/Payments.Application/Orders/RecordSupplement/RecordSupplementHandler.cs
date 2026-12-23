using Common.Application;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Application.Orders.RecordSupplement;

public sealed class RecordSupplementHandler(IPaymentOrderStore orders)
    : ICommandHandler<RecordSupplementCommand, Result>
{
    public async Task<Result> HandleAsync(RecordSupplementCommand command, CancellationToken ct)
    {
        PaymentIntentId payment = new(new OrderId(command.OrderId), command.Sequence);

        // The order's lock, which the authorisation, the close and a cancellation each take first (ADR-049).
        await orders.LockAsync(payment.Order, ct);
        await orders.RecordSupplementAsync(payment, command.Amount, command.Currency, ct);

        return Result.Success();
    }
}
