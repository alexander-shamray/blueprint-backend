using Common.Application;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.SettleSupplement;

/// <summary>Applies the amendment a paid supplement was for, or closes it as unpaid; <see cref="Order"/> owns both.
/// </summary>
public sealed class SettleSupplementHandler(IOrderRepository orders, TimeProvider clock)
    : ICommandHandler<SettleSupplementCommand, Result>
{
    public async Task<Result> HandleAsync(SettleSupplementCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        if (command.Paid)
            order.ApplySupplement(command.Sequence, clock.GetUtcNow());
        else
            order.CloseUnpaid(command.Sequence, clock.GetUtcNow());

        return Result.Success();
    }
}
