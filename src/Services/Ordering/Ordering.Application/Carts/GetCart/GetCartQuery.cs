using Common.Application;

namespace Ordering.Application.Carts.GetCart;

/// <summary>The caller's own cart, priced now.</summary>
public sealed record GetCartQuery : IQuery<CartView>;
