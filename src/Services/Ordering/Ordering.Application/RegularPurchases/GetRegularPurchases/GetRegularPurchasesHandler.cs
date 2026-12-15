using Common.Application;
using Ordering.Domain.Orders;

namespace Ordering.Application.RegularPurchases.GetRegularPurchases;

public sealed class GetRegularPurchasesHandler(
    IRegularPurchaseReader profiles,
    RegularPurchaseOptions options,
    ICurrentUser currentUser,
    TimeProvider clock)
    : IQueryHandler<GetRegularPurchasesQuery, RegularPurchasesView>
{
    public async Task<RegularPurchasesView> HandleAsync(GetRegularPurchasesQuery query, CancellationToken ct)
    {
        // A subject that is no GUID has bought nothing, and a read never throws over one (§11.4).
        if (!currentUser.TryGetId(out Guid id))
            return new RegularPurchasesView(Recorded: true, []);

        RegularPurchaseProfile profile = await profiles.GetAsync(new CustomerId(id), ct);
        DateTimeOffset now = clock.GetUtcNow();

        return new RegularPurchasesView(profile.Recorded, [.. profile.Products.Select(p => View(p, now))]);
    }

    private RegularPurchaseView View(NamedRegularPurchase product, DateTimeOffset now) =>
        new(
            product.Purchase.Product.Value,
            product.Name,
            product.Unit,
            product.Purchase.Days,
            Math.Round((decimal)product.Purchase.Interval.TotalDays, 1),
            product.Purchase.LastBoughtAt,
            product.Purchase.LastQuantity,
            product.Purchase.RunsOutAt,
            SupplyCodes.Of(product.Purchase.SupplyAt(now, options.RunningOutAhead)));
}
