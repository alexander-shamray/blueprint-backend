using Common.Application;
using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Application.Privacy;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.PlaceOrder;

/// <summary>§6.4's handler: thin, with every business rule in <see cref="Order"/>.</summary>
/// <remarks><see cref="ICurrentUser"/> is the only source of the subject, on an HTTP-only path (§11.4).</remarks>
public sealed class PlaceOrderHandler(
    IOrderRepository orders,
    IProductPriceReader prices,
    IPersonalDataErasureRepository erasures,
    TaxOptions tax,
    ICurrentUser currentUser,
    TimeProvider clock)
    : ICommandHandler<PlaceOrderCommand, Result<Guid>>
{
    public async Task<Result<Guid>> HandleAsync(PlaceOrderCommand command, CancellationToken ct)
    {
        // Distinct, since each id is a SQL parameter and Order.AddLine merges a repeated product anyway.
        ProductId[] productIds = [.. command.Items.Select(i => new ProductId(i.ProductId)).Distinct()];
        IReadOnlyDictionary<ProductId, PricedProduct> priceList =
            await prices.GetAsync(productIds, command.Currency, ct);

        ProductId[] missing = [.. productIds.Where(id => !priceList.ContainsKey(id))];
        if (missing.Length > 0)
            return Result.Failure<Guid>(OrderErrors.ProductsUnavailable(missing));

        // Each line on its own, as the quote judges it, so a merged sum cannot pass two lines that are off the step.
        ProductId[] offStep =
        [
            .. command.Items
                .Where(i => i.Quantity % priceList[new ProductId(i.ProductId)].QuantityStep != 0)
                .Select(i => new ProductId(i.ProductId))
                .Distinct()
        ];
        if (offStep.Length > 0)
            return Result.Failure<Guid>(OrderErrors.QuantitiesOffStep(offStep));

        // One line a product, as Order.AddLine keeps them, so both checks below judge the amounts stored.
        (ProductId Product, Money UnitPrice, Money Amount, Money UpperAmount, TaxRate Tax)[] lines =
        [
            .. command.Items
                .GroupBy(i => new ProductId(i.ProductId))
                .Select(g =>
                {
                    PricedProduct priced = priceList[g.Key];
                    decimal quantity = g.Sum(i => i.Quantity);
                    decimal bound = UnitsOfMeasure.UpperBound(quantity, priced.QuantityTolerance, priced.Unit);
                    return (
                        g.Key,
                        priced.UnitPrice,
                        priced.UnitPrice * quantity,
                        priced.UnitPrice * bound,
                        tax.RateFor(priced.TaxCategory));
                })
        ];

        // A priced fraction that rounds to nothing would be sold for nothing; a free product stays free (ADR-311).
        ProductId[] costless =
            [.. lines.Where(l => l.UnitPrice.Amount > 0 && l.Amount.Amount == 0).Select(l => l.Product)];
        if (costless.Length > 0)
            return Result.Failure<Guid>(OrderErrors.QuantitiesBelowMinorUnit(costless));

        // The last point before the order exists, on the authorisation amount, the larger one consumers record
        // (ADR-315).
        Money authorisation = OrderBreakdown
            .Of(
                command.Currency,
                tax.PricesIncludeTax,
                lines.Select(l => (l.UpperAmount, Money.Zero(command.Currency), l.Tax)),
                [])
            .Total();
        if (authorisation.Amount >= OrderAmounts.Ceiling)
            return Result.Failure<Guid>(OrderErrors.TotalBeyondCeiling);

        IEnumerable<OrderItem> items = command.Items.Select(i =>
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
        });

        if (!SubstitutionPolicies.TryParse(command.Substitution, out SubstitutionPolicy substitution))
        {
            throw new InvalidOperationException(
                "PlaceOrderCommand reached the handler with an unknown policy; the validator refuses that (§6.4).");
        }

        // Read in the unit that inserts the order, so a holder can tell an order placed after an erasure from the
        // one the erasure was for (ADR-099), and under the lock (ADR-137), so an erasure is read here or erases it.
        await erasures.LockSubjectAsync(currentUser.Id, ct);
        DateTimeOffset placedAt = clock.GetUtcNow();
        IReadOnlyList<Guid> erasedUnder = await erasures.RequestsErasingAsync(currentUser.Id, placedAt, ct);

        var order = Order.Place(
            new CustomerId(currentUser.Id),
            command.ShippingAddress.ToDomain(),
            items,
            command.Currency,
            erasedUnder,
            placedAt,
            substitution,
            tax.PricesIncludeTax);

        orders.Add(order);

        // No metric here: a count inside the transaction is repeated by a replay; the projection records it (§13.3).
        return Result.Success(order.Id.Value);
    }
}
