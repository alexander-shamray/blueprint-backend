using Ordering.Application.Carts.GetCart;
using Ordering.Application.Orders.QuoteOrder;

namespace Ordering.Application.Carts.Sharing.GetSharedCart;

/// <summary>A shared cart, and nothing of who shared it (ADR-355).</summary>
/// <param name="Own">True where the caller is signed in and shared it themselves, so there is no copy to take.
/// </param>
/// <param name="Currency">The sender's; a copy taken into a cart that has one is priced in that.</param>
/// <param name="Quote">As <see cref="CartView.Quote"/>, and <paramref name="Problem"/> as its own.</param>
public sealed record SharedCartView(
    bool Own,
    DateTimeOffset ExpiresAt,
    string Currency,
    IReadOnlyList<CartLineView> Lines,
    OrderQuote? Quote,
    CartProblem? Problem);
