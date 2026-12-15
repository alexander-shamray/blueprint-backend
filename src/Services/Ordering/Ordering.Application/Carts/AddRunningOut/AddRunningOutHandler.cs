using Common.Application;
using Common.Contracts.Ordering.V1;
using Ordering.Application.Orders;
using Ordering.Application.Privacy;
using Ordering.Application.RegularPurchases;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;
using Ordering.Domain.RegularPurchases;

namespace Ordering.Application.Carts.AddRunningOut;

/// <summary>Adds each product the cart does not hold yet at what was bought last, so a repeat changes nothing
/// (ADR-353).</summary>
public sealed class AddRunningOutHandler(
    ICartRepository carts,
    IRegularPurchaseReader profiles,
    IProductPriceReader prices,
    IPersonalDataErasureRepository erasures,
    RegularPurchaseOptions options,
    ICurrentUser currentUser,
    TimeProvider clock)
    : ICommandHandler<AddRunningOutCommand, Result<RunningOutAdded>>
{
    public async Task<Result<RunningOutAdded>> HandleAsync(AddRunningOutCommand command, CancellationToken ct)
    {
        CustomerId customer = new(currentUser.Id);
        await erasures.LockSubjectAsync(customer.Value, ct);   // ADR-137

        DateTimeOffset now = clock.GetUtcNow();
        Cart? cart = await carts.GetAsync(customer, ct);
        RegularPurchase[] due =
        [
            .. (await profiles.GetAsync(customer, ct)).Products
                .Select(p => p.Purchase)
                .Where(p => p.SupplyAt(now, options.RunningOutAhead) == Supply.RunningOut)
                .Where(p => cart?.Holds(p.Product) != true)
        ];

        IReadOnlyDictionary<ProductId, PricedProduct> priceList =
            await prices.GetAsync([.. due.Select(p => p.Product)], command.Currency, ct);
        CartLine[] wanted =
        [
            .. due
                .Where(p => priceList.ContainsKey(p.Product))
                .Select(p => new CartLine(p.Product, Orderable(p.LastQuantity, priceList[p.Product].QuantityStep)))
                .Where(l => !priceList[l.Product].CostsNothingAt(l.Quantity))
                .Take(OrderLimits.MaxLines - (cart?.Lines.Count ?? 0))
        ];

        // Only for a line to put in it, so asking with nothing due makes no row.
        if (wanted.Length > 0 && cart is null)
        {
            cart = Cart.Open(customer, command.Currency, now);
            carts.Add(cart);
        }

        foreach (CartLine line in wanted)
            cart!.Set(line.Product, line.Quantity, command.Currency, now);

        ProductId[] added = [.. wanted.Select(l => l.Product)];

        return Result.Success(new RunningOutAdded(added, [.. due.Select(p => p.Product).Except(added)]));
    }

    /// <summary>The nearest quantity an order takes, since a line may have been packed off the step (ADR-319) and a
    /// day's orders may come to more than one order's bound.</summary>
    private static decimal Orderable(decimal quantity, decimal step)
    {
        decimal steps = Math.Round(quantity / step, MidpointRounding.AwayFromZero);

        return Math.Max(1m, Math.Min(steps, Math.Floor(OrderLimits.MaxQuantity / step))) * step;
    }
}
