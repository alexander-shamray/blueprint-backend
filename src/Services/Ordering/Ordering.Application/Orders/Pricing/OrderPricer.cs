using Common.Application;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Pricing;

/// <summary>The one computation of an order's figures, behind the quote and <c>PlaceOrder</c> (ADR-345).</summary>
public sealed class OrderPricer(
    IProductPriceReader prices,
    IPricingStep pricing,
    ICurrentUser currentUser,
    TaxOptions tax,
    PricingOptions options)
{
    public async Task<Result<PricedOrder>> PriceAsync(IOrderContent content, CancellationToken ct)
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
                .Where(i => i.Quantity % priceList[new ProductId(i.ProductId)].QuantityStep != 0)
                .Select(i => new ProductId(i.ProductId))
                .Distinct()
        ];
        if (offStep.Length > 0)
            return Result.Failure<PricedOrder>(OrderErrors.QuantitiesOffStep(offStep));

        // One line a product, as Order.AddLine keeps them, so what is judged below is the amounts stored.
        PricingLine[] lines =
        [
            .. content.Items
                .GroupBy(i => new ProductId(i.ProductId))
                .Select(g =>
                {
                    PricedProduct priced = priceList[g.Key];
                    decimal quantity = g.Sum(i => i.Quantity);
                    return new PricingLine(g.Key, quantity, priced.Unit, priced.UnitPrice * quantity);
                })
        ];

        // A priced fraction that rounds to nothing would be sold for nothing; a free product stays free (ADR-311).
        ProductId[] costless =
            [.. lines.Where(l => priceList[l.Product].UnitPrice.Amount > 0 && l.Amount.Amount == 0)
                .Select(l => l.Product)];
        if (costless.Length > 0)
            return Result.Failure<PricedOrder>(OrderErrors.QuantitiesBelowMinorUnit(costless));

        Money subtotal = lines.Aggregate(Money.Zero(content.Currency), (sum, line) => sum + line.Amount);
        AddressDto address = content.ShippingAddress;
        Result<PricingAnswer> answer = await pricing.QuoteAsync(
            new PricingRequest(
                currentUser.TryGetId(out Guid customer) ? new CustomerId(customer) : null,
                lines,
                subtotal,
                new PricingDestination(
                    address.PostalCode,
                    address.City,
                    address.Country.ToUpperInvariant(),
                    address.Latitude,
                    address.Longitude),
                [.. (content.Codes ?? []).Distinct(StringComparer.Ordinal)]),
            ct);
        if (answer.IsFailure)
            return Result.Failure<PricedOrder>(answer.Error);

        List<ChargeItem> charges =
            [.. answer.Value.Charges.Select(c => new ChargeItem(c.Kind, c.Amount, tax.RateFor(c.TaxCategory)))];
        // The customer's own amount, so never the pricing step's to answer (ADR-339).
        if (content.Tip is > 0m and var tip)
        {
            charges.Add(
                new ChargeItem(
                    ChargeKind.Tip,
                    Money.Of(tip, content.Currency),
                    tax.RateFor(options.TipTaxCategory)));
        }

        OrderItem[] items =
        [
            .. content.Items.Select(i =>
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
                    tax.RateFor(priced.TaxCategory));
            })
        ];

        return Result.Success(
            new PricedOrder(items, charges, answer.Value.Discounts, content.Currency, tax.PricesIncludeTax));
    }
}
