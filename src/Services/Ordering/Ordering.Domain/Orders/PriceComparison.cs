using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>What an order would come to at the current prices, computed without changing it.</summary>
/// <param name="Changed">The lines whose price is not the one held, and no other.</param>
/// <param name="AuthorisationAmount">As <see cref="Order.AuthorisationAmount"/> counts it.</param>
/// <param name="Rises">Either amount rose: goods sold by weight can cost less as ordered, more at their bound.</param>
public sealed record PriceComparison(
    IReadOnlyList<(OrderLineId Line, decimal Held, decimal Current)> Changed,
    Money Total,
    Money AuthorisationAmount,
    bool Rises);
