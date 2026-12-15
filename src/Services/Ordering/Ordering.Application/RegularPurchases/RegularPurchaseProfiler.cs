using Common.Contracts.Ordering.V1;
using Ordering.Domain.Orders;
using Ordering.Domain.RegularPurchases;

namespace Ordering.Application.RegularPurchases;

/// <summary>Derives a customer's profile afresh from their orders, whatever it held (ADR-353).</summary>
public sealed class RegularPurchaseProfiler(
    IRegularPurchaseStore store,
    RegularPurchaseOptions options,
    TimeProvider clock)
{
    /// <summary>The most products a profile holds, no more than a cart has room for.</summary>
    public const int MaxProducts = OrderLimits.MaxLines;

    /// <summary>Called under the customer's lock, so an erasure or a switch is wholly before it or after.</summary>
    public async Task RefreshAsync(CustomerId customer, CancellationToken ct)
    {
        if (await store.IsSwitchedOffAsync(customer, ct))
            return;

        IReadOnlyList<PurchaseDay> purchases = await store.GetPurchasesAsync(
            customer,
            clock.GetUtcNow() - options.Window,
            options.MinPurchaseDays,
            ct);

        RegularPurchase[] regular =
        [
            .. RegularPurchase
                .From(purchases, options.MinPurchaseDays, options.Window)
                .OrderByDescending(p => p.LastBoughtAt)
                .Take(MaxProducts)
        ];

        await store.ReplaceAsync(customer, regular, ct);
    }
}
