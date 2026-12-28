using Common.Application;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.RepriceOrder;

/// <summary>Gives an order the current prices or puts them to its customer; <see cref="Order.Reprice"/> decides.
/// </summary>
public sealed class RepriceOrderHandler(
    IOrderRepository orders,
    IProductPriceReader prices,
    TaxOptions tax,
    IPriceHoldRules hold,
    TimeProvider clock)
    : ICommandHandler<RepriceOrderCommand, Result>
{
    public async Task<Result> HandleAsync(RepriceOrderCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        PriceComparison comparison = await HeldPrices.CompareAsync(order, prices, tax, ct);
        order.Reprice(
            command.Attempt,
            comparison,
            hold.Current.ConsentTimeout,
            OrderAmounts.Ceiling,
            clock.GetUtcNow());

        return Result.Success();
    }
}
