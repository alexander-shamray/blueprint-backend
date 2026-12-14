using Common.Application;
using Ordering.Application.Orders.Pricing;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.PlaceOrder;

/// <summary>Prices an order and reserves its discounts before its transaction opens, which waits on no third party
/// (§6.3, ADR-347, ADR-352).</summary>
public sealed class PlaceOrderPricing(
    OrderPricer pricer,
    IPricingStep step,
    PricedOrderContext pricing,
    IIdempotencyMarkerStore markers,
    IdempotencyContext idempotency)
    : IPipelineBehavior<PlaceOrderCommand, Result<Guid>>
{
    public async Task<Result<Guid>> HandleAsync(
        PlaceOrderCommand request,
        NextDelegate<Result<Guid>> next,
        CancellationToken ct)
    {
        // Ahead of §6.3's own read, or an order that exists could be answered with what pricing says today (§8.5).
        if (idempotency.Key is { } key && await markers.ExistsAsync(key, ct))
            throw new CommandAlreadyCommittedException(key);

        OrderId order = OrderId.New();
        bool placed = false;
        try
        {
            Result<PricedOrder> priced = await pricer.PriceAsync(request, order, ct);
            if (priced.IsFailure)
                return Result.Failure<Guid>(priced.Error);

            pricing.Priced = priced.Value;
            Result<Guid> result = await next();
            placed = result.IsSuccess;
            return result;
        }
        finally
        {
            // A scope may dispatch twice, so the figures live for this dispatch only, as §8.5's key does.
            pricing.Priced = null;

            // On a refusal and a fault alike. A commit whose answer was lost has kept its own (ADR-352).
            if (!placed)
                await step.GiveBackAsync(order);
        }
    }
}
