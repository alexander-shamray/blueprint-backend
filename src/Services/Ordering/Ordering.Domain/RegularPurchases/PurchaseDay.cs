using Ordering.Domain.Orders;

namespace Ordering.Domain.RegularPurchases;

/// <summary>How much of a product one customer's orders of one UTC day hold.</summary>
/// <param name="BoughtAt">When the last of them was placed.</param>
public sealed record PurchaseDay(ProductId Product, DateTimeOffset BoughtAt, decimal Quantity);
