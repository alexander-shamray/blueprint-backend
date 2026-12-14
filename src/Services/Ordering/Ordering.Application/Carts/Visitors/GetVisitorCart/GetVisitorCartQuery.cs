using Common.Application;
using Ordering.Application.Carts.GetCart;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.Visitors.GetVisitorCart;

/// <summary>A visitor's cart, priced now; an unknown key and none at all are both an empty one (ADR-350).</summary>
public sealed record GetVisitorCartQuery(VisitorCartKey? Cart) : IQuery<CartView>;
