using Ordering.Domain.Orders;

namespace Ordering.Domain.Carts;

/// <summary>One product and how much of it, with no price, which is today's and never the cart's (ADR-349).</summary>
public sealed record CartLine(ProductId Product, decimal Quantity);
