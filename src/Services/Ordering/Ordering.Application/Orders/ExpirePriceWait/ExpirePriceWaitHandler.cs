using Common.Application;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.ExpirePriceWait;

/// <summary>Ends an order nobody priced or nobody answered for; <see cref="Order.ExpirePriceWait"/> decides.</summary>
public sealed class ExpirePriceWaitHandler(IOrderRepository orders, TimeProvider clock)
    : ICommandHandler<ExpirePriceWaitCommand, Result>
{
    public async Task<Result> HandleAsync(ExpirePriceWaitCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        order.ExpirePriceWait(command.Attempt, clock.GetUtcNow());

        return Result.Success();
    }
}
