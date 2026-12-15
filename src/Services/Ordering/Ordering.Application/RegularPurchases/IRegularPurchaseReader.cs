using Ordering.Domain.Orders;
using Ordering.Domain.RegularPurchases;

namespace Ordering.Application.RegularPurchases;

/// <summary>The profile as it is stored, for the view and for the cart (§6.5).</summary>
public interface IRegularPurchaseReader
{
    Task<RegularPurchaseProfile> GetAsync(CustomerId customer, CancellationToken ct);
}

/// <param name="Recorded">False once the customer switched it off, and then <paramref name="Products"/> is empty.
/// </param>
/// <param name="Products">The soonest to run out first.</param>
public sealed record RegularPurchaseProfile(bool Recorded, IReadOnlyList<NamedRegularPurchase> Products);

/// <param name="Name">Null where no event that names the product has reached Ordering (ADR-333).</param>
public sealed record NamedRegularPurchase(RegularPurchase Purchase, string? Name, string Unit);
