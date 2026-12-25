using Common.Application;
using Ordering.Application.Orders;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Application.Orders.Pricing;
using Ordering.Application.Orders.QuoteOrder;
using Ordering.Domain.Carts;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Application.Carts.GetCart;

/// <summary>Prices a cart with the code that places an order, less what no order could take (ADR-349).</summary>
public sealed class CartPricer(IProductPriceReader prices, OrderPricer pricer, TimeProvider clock)
{
    /// <param name="cart">Null where there is none, which is shown as an empty one.</param>
    /// <param name="customer">Null for a visitor, of whom the pricing step is told nothing (ADR-350).</param>
    public async Task<CartView> ViewAsync(CartContents? cart, CustomerId? customer, CancellationToken ct)
    {
        if (cart is null)
            return CartView.None;

        IReadOnlyDictionary<ProductId, PricedProduct> priceList =
            await prices.GetAsync([.. cart.Lines.Select(l => l.Product)], cart.Currency, ct);

        CartLineView[] lines = [.. cart.Lines.Select(l => View(l, priceList.GetValueOrDefault(l.Product)))];
        PlaceOrderItem[] available =
        [
            .. lines
                .Where(l => l.Availability == CartLineAvailability.Available)
                .Select(l => new PlaceOrderItem(l.ProductId, l.Quantity))
        ];

        (OrderQuote? quote, CartProblem? problem) = available.Length > 0
            ? await PriceAsync(cart, pricer.Goods(available, cart.Currency, priceList), customer, ct)
            : (null, null);

        return new CartView(
            cart.Version,
            cart.Currency,
            lines,
            cart.Codes,
            cart.Destination,
            quote,
            problem,
            cart.IsCopy);
    }

    private static CartLineView View(CartLine line, PricedProduct? product) =>
        new(
            line.Product.Value,
            line.Quantity,
            product switch
            {
                null => CartLineAvailability.Unavailable,
                _ when product.IsOffStep(line.Quantity) => CartLineAvailability.QuantityOffStep,
                _ when product.CostsNothingAt(line.Quantity) => CartLineAvailability.QuantityBelowMinorUnit,
                _ => CartLineAvailability.Available
            },
            product?.Name,
            product?.Unit,
            product?.QuantityStep,
            product?.UnitPrice.Amount);

    private async Task<(OrderQuote? Quote, CartProblem? Problem)> PriceAsync(
        CartContents cart,
        PricedGoods goods,
        CustomerId? customer,
        CancellationToken ct)
    {
        // No tip: it is the customer's to set at checkout, and no price of the cart's.
        Result<PricedOrder> priced = await pricer.PriceAsync(
            goods,
            customer,
            Destination(cart.Destination),
            cart.Codes,
            tip: null,
            reserveFor: null,
            ct);

        // A refused code or a pricing service that is down still leaves a cart to show, at what its goods cost.
        PricedOrder order = priced.IsSuccess ? priced.Value : pricer.Alone(goods);

        // The address an erasure leaves, since no figure is read off one, nor off a customer.
        Result<Order> placed = order.Place(default, Address.Erased, [], clock.GetUtcNow());

        return placed.IsSuccess
            ? (OrderQuote.Of(placed.Value), priced.IsFailure ? Problem(priced.Error) : null)
            : (null, Problem(placed.Error));
    }

    private static CartProblem Problem(Error error) => new(
        error.Code,
        error.Description,
        Text(error, OrderErrors.RefusedCodeMember),
        Text(error, OrderErrors.ReasonMember));

    private static string? Text(Error error, string member) =>
        error.Texts.FirstOrDefault(t => t.Member == member)?.Value;

    private static PricingDestination? Destination(CartDestination? destination) =>
        destination is null
            ? null
            : new PricingDestination(
                destination.PostalCode,
                destination.City,
                destination.Country.ToUpperInvariant(),
                null,
                null);
}
