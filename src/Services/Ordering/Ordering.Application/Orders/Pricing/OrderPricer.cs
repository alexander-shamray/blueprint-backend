using Common.Application;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Pricing;

/// <summary>The one computation of an order's figures, behind the quote, <c>PlaceOrder</c> and the cart (ADR-345).
/// </summary>
public sealed class OrderPricer(
    IProductPriceReader prices,
    IPricingStep pricing,
    ICurrentUser currentUser,
    TaxOptions tax,
    PricingOptions options)
{
    /// <summary>Reserves the discounts for <paramref name="reserveFor"/>, or quotes alone where it is null (ADR-352).
    /// </summary>
    public async Task<Result<PricedOrder>> PriceAsync(
        IOrderContent content,
        OrderId? reserveFor,
        CancellationToken ct)
    {
        // Distinct, since each id is a SQL parameter and Order.AddLine merges a repeated product anyway.
        ProductId[] productIds = [.. content.Items.Select(i => new ProductId(i.ProductId)).Distinct()];
        IReadOnlyDictionary<ProductId, PricedProduct> priceList =
            await prices.GetAsync(productIds, content.Currency, ct);

        ProductId[] missing = [.. productIds.Where(id => !priceList.ContainsKey(id))];
        if (missing.Length > 0)
            return Result.Failure<PricedOrder>(OrderErrors.ProductsUnavailable(missing));

        // Each line on its own, so a merged sum cannot pass two lines that are off the step.
        ProductId[] offStep =
        [
            .. content.Items
                .Where(i => priceList[new ProductId(i.ProductId)].IsOffStep(i.Quantity))
                .Select(i => new ProductId(i.ProductId))
                .Distinct()
        ];
        if (offStep.Length > 0)
            return Result.Failure<PricedOrder>(OrderErrors.QuantitiesOffStep(offStep));

        PricedGoods goods = Goods(content.Items, content.Currency, priceList);

        ProductId[] costless =
            [.. goods.Lines.Where(l => priceList[l.Product].CostsNothingAt(l.Quantity)).Select(l => l.Product)];
        if (costless.Length > 0)
            return Result.Failure<PricedOrder>(OrderErrors.QuantitiesBelowMinorUnit(costless));

        AddressDto address = content.ShippingAddress;
        return await PriceAsync(
            goods,
            currentUser.TryGetId(out Guid customer) ? new CustomerId(customer) : null,
            new PricingDestination(
                address.PostalCode,
                address.City,
                address.Country.ToUpperInvariant(),
                address.Latitude,
                address.Longitude),
            content.Codes ?? [],
            content.Tip,
            reserveFor,
            ct);
    }

    /// <summary>What these come to at these prices, each of which the caller has judged an order could take.</summary>
    public PricedGoods Goods(
        IReadOnlyList<PlaceOrderItem> content,
        string currency,
        IReadOnlyDictionary<ProductId, PricedProduct> priceList)
    {
        // One line a product, as Order.AddLine keeps them, so what is judged is the amounts stored.
        PricingLine[] lines =
        [
            .. content
                .GroupBy(i => new ProductId(i.ProductId))
                .Select(g =>
                {
                    PricedProduct priced = priceList[g.Key];
                    decimal quantity = g.Sum(i => i.Quantity);
                    return new PricingLine(g.Key, quantity, priced.Unit, priced.UnitPrice * quantity);
                })
        ];

        OrderItem[] items =
        [
            .. content.Select(i =>
            {
                var id = new ProductId(i.ProductId);
                PricedProduct priced = priceList[id];
                return new OrderItem(
                    id,
                    priced.Unit,
                    i.Quantity,
                    priced.UnitPrice,
                    priced.QuantityTolerance,
                    priced.Name,
                    tax.RateFor(priced.TaxCategory),
                    i.LocationId is { } location ? new LocationId(location) : null);
            })
        ];

        return new PricedGoods(
            items,
            lines,
            lines.Aggregate(Money.Zero(currency), (sum, line) => sum + line.Amount));
    }

    /// <summary>The goods with what the pricing step puts beside them, or why it answers nothing.</summary>
    public async Task<Result<PricedOrder>> PriceAsync(
        PricedGoods goods,
        CustomerId? customer,
        PricingDestination? destination,
        IReadOnlyList<string> codes,
        decimal? tip,
        OrderId? reserveFor,
        CancellationToken ct)
    {
        string currency = goods.Subtotal.Currency;
        PricingRequest request = new(
            customer,
            goods.Lines,
            goods.Subtotal,
            destination,
            [.. codes.Distinct(StringComparer.Ordinal)]);
        Result<PricingAnswer> answer = reserveFor is { } order
            ? await pricing.ReserveAsync(order, request, ct)
            : await pricing.QuoteAsync(request, ct);
        if (answer.IsFailure)
            return Result.Failure<PricedOrder>(answer.Error);

        List<ChargeItem> charges =
            [.. answer.Value.Charges.Select(c => new ChargeItem(c.Kind, c.Amount, tax.RateFor(c.TaxCategory)))];
        // The customer's own amount, so never the pricing step's to answer (ADR-339).
        if (tip is > 0m and var given)
        {
            charges.Add(
                new ChargeItem(
                    ChargeKind.Tip,
                    Money.Of(given, currency),
                    tax.RateFor(options.TipTaxCategory)));
        }

        return Result.Success(
            new PricedOrder(
                goods.Items,
                charges,
                answer.Value.Discounts,
                currency,
                tax.PricesIncludeTax,
                reserveFor));
    }

    /// <summary>The goods with nothing beside them, for a cart the pricing step priced nothing of (ADR-349).</summary>
    public PricedOrder Alone(PricedGoods goods) =>
        new(goods.Items, [], [], goods.Subtotal.Currency, tax.PricesIncludeTax);
}
