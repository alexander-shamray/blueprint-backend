using Ordering.Domain.Orders;
using Ordering.Domain.RegularPurchases;

namespace Ordering.Application.RegularPurchases;

/// <summary>The profile's rows and the orders they are derived from, in the unit of work's transaction (ADR-353).
/// </summary>
/// <remarks>Each call but the first is made under the customer's lock (ADR-137).</remarks>
public interface IRegularPurchaseStore
{
    /// <summary>Whose order it is; null where there is none, or its customer was erased.</summary>
    Task<CustomerId?> CustomerOfAsync(OrderId order, CancellationToken ct);

    /// <summary>What the customer's confirmed orders hold, a row a product and day, of products bought on at least
    /// <paramref name="minDays"/> days.</summary>
    Task<IReadOnlyList<PurchaseDay>> GetPurchasesAsync(
        CustomerId customer,
        DateTimeOffset since,
        int minDays,
        CancellationToken ct);

    Task ReplaceAsync(CustomerId customer, IReadOnlyList<RegularPurchase> purchases, CancellationToken ct);

    Task<bool> IsSwitchedOffAsync(CustomerId customer, CancellationToken ct);

    /// <summary>Records the customer's choice; a repeat keeps the first.</summary>
    /// <param name="erasedUnder">The erasure requests they were already under, whose reissue keeps it (ADR-099).
    /// </param>
    Task SwitchOffAsync(
        CustomerId customer,
        IReadOnlyList<Guid> erasedUnder,
        DateTimeOffset at,
        CancellationToken ct);

    Task SwitchOnAsync(CustomerId customer, CancellationToken ct);
}
