using Common.Application;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.CheckHeldPrices;

/// <summary>Holds an order's prices for longer or says they moved; <see cref="Order.CheckHeldPrices"/> decides.
/// </summary>
public sealed class CheckHeldPricesHandler(
    IOrderRepository orders,
    IProductPriceReader prices,
    TaxOptions tax,
    TimeProvider clock)
    : ICommandHandler<CheckHeldPricesCommand, Result>
{
    public async Task<Result> HandleAsync(CheckHeldPricesCommand command, CancellationToken ct)
    {
        Order? order = await orders.GetAsync(new OrderId(command.OrderId), ct);
        if (order is null)
            return Result.Failure(OrderErrors.NotFound);

        PriceComparison comparison = await HeldPrices.CompareAsync(order, prices, tax, ct);
        order.CheckHeldPrices(command.Attempt, comparison, clock.GetUtcNow());

        return Result.Success();
    }
}
