using Common.Application;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Pricing;

/// <summary>An order's goods at their prices, before anything is asked of the pricing step.</summary>
/// <param name="Lines">One a product, as the order keeps them, where <paramref name="Items"/> may repeat one.</param>
public sealed record PricedGoods(
    IReadOnlyList<OrderItem> Items,
    IReadOnlyList<PricingLine> Lines,
    Money Subtotal);

/// <summary>What <see cref="OrderPricer"/> found an order to be made of, before anybody places it.</summary>
/// <param name="ReservedFor">The id its discounts are held under, which the order takes; null for a quote (ADR-352).
/// </param>
public sealed record PricedOrder(
    IReadOnlyList<OrderItem> Items,
    IReadOnlyList<ChargeItem> Charges,
    IReadOnlyList<DiscountItem> Discounts,
    string Currency,
    bool PricesIncludeTax,
    OrderId? ReservedFor = null)
{
    /// <summary>The order itself, which a quote reads and drops and <c>PlaceOrderHandler</c> adds (ADR-345).</summary>
    /// <param name="hold">How long its prices are held; a quote, which holds none, passes none.</param>
    /// <param name="paymentChannel">The one asked for, which the order says once and does not keep.</param>
    public Result<Order> Place(
        CustomerId customer,
        Address shippingAddress,
        IReadOnlyList<Guid> erasedUnder,
        DateTimeOffset now,
        SubstitutionPolicy substitution = SubstitutionPolicy.Ask,
        PriceHoldRules? hold = null,
        string? paymentChannel = null)
    {
        var order = Order.Place(
            customer,
            shippingAddress,
            Items,
            Currency,
            erasedUnder,
            now,
            substitution,
            PricesIncludeTax,
            Charges,
            Discounts,
            ReservedFor,
            hold,
            paymentChannel);

        // On the authorisation amount, the larger of the two and the one consumers record (ADR-315).
        return order.AuthorisationAmount.Amount >= OrderAmounts.Ceiling
            ? Result.Failure<Order>(OrderErrors.TotalBeyondCeiling)
            : Result.Success(order);
    }
}
