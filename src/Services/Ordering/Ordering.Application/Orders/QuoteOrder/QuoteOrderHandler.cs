using Common.Application;
using Ordering.Application.Orders.Pricing;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.QuoteOrder;

/// <summary>Reads the figures off the order <c>PlaceOrderHandler</c> would add, and adds none (ADR-345).</summary>
public sealed class QuoteOrderHandler(OrderPricer pricer, TimeProvider clock)
    : IQueryHandler<QuoteOrderQuery, Result<OrderQuote>>
{
    public async Task<Result<OrderQuote>> HandleAsync(QuoteOrderQuery query, CancellationToken ct)
    {
        Result<PricedOrder> priced = await pricer.PriceAsync(query, null, ct);
        if (priced.IsFailure)
            return Result.Failure<OrderQuote>(priced.Error);

        // No customer: no figure depends on one, and a read never throws over a subject that is no GUID (§11.4).
        Result<Order> order = priced.Value.Place(
            default,
            query.ShippingAddress.ToDomain(),
            [],
            clock.GetUtcNow());

        return order.IsFailure
            ? Result.Failure<OrderQuote>(order.Error)
            : Result.Success(OrderQuote.Of(order.Value));
    }
}
