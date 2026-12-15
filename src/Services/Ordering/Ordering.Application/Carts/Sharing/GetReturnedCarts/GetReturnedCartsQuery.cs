using Common.Application;

namespace Ordering.Application.Carts.Sharing.GetReturnedCarts;

/// <summary>The copies sent back to the caller that they have not settled (ADR-355).</summary>
public sealed record GetReturnedCartsQuery : IQuery<IReadOnlyList<ReturnedCartView>>;
